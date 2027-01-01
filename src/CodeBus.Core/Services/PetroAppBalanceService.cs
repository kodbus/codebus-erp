using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// أرصدة بتروآب كما قرأها الجالب (أمر المالك ٣٠ ديسمبر): آخر قراءة ناجحة، ونص تنبيه جاهز
/// يُرسله الموظف بنفسه من شاشة الدردشة. لا إنذار تلقائي ولا إرسال من البرنامج.
/// </summary>
public sealed class PetroAppBalanceService
{
    /// <summary>حد التنبيه الافتراضي على «إجمالي رصيد الشركة» (قابل للتعديل من الإعدادات).</summary>
    public const decimal DefaultThreshold = 20000m;
    public const string ThresholdKey = "petroapp.balanceThreshold";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public PetroAppBalanceService(CodeBusDbContext db, IAppClock clock) { _db = db; _clock = clock; }

    public sealed record Snapshot(bool HasReading, decimal? Main, decimal? Total, string? TotalSource,
        DateTime? AtUtc, bool Ok, string? Error, DateTime? LastAttemptUtc, int MinutesOld)
    {
        /// <summary>قديمة إذا مرّت ٦ ساعات بلا قراءة ناجحة.</summary>
        public bool Stale => !HasReading || MinutesOld >= 360;
    }

    public async Task<Snapshot> SnapshotAsync(CancellationToken ct = default)
    {
        var last = await _db.PetroAppBalances.AsNoTracking().OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        var lastOk = await _db.PetroAppBalances.AsNoTracking().Where(x => x.Ok && x.MainBalance != null)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (lastOk is null)
            return new Snapshot(false, null, null, null, null, false, last?.ErrorCode, last?.AtUtc, 0);
        var minutes = (int)Math.Max(0, (_clock.UtcNow - lastOk.AtUtc).TotalMinutes);
        return new Snapshot(true, lastOk.MainBalance, lastOk.TotalBalance, lastOk.TotalSource,
            lastOk.AtUtc, true, last?.Ok == true ? null : last?.ErrorCode, last?.AtUtc, minutes);
    }

    public async Task<decimal> ThresholdAsync(CancellationToken ct = default)
    {
        var raw = await new SettingsService(_db).GetAsync(ThresholdKey, "", ct);
        return decimal.TryParse((raw ?? "").Replace(",", "").Trim(), System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : DefaultThreshold;
    }

    /// <summary>نص التنبيه الجاهز — بلا رقم مخترع: إن لم توجد قراءة ناجحة يقولها صريحًا.</summary>
    public async Task<string> MessageAsync(CancellationToken ct = default)
    {
        var s = await SnapshotAsync(ct);
        var th = await ThresholdAsync(ct);
        if (!s.HasReading)
            return "تنبيه رصيد بتروآب: لا توجد قراءة ناجحة بعد — لم يُقرأ الرصيد من البوابة حتى الآن. " +
                   (s.Error is null ? "" : $"آخر خطأ: {s.Error}. ") + "— كود باص";
        var when = Fmt.DateTime12(s.AtUtc!.Value);
        var text = $"تنبيه رصيد بتروآب\n" +
                   $"رصيد الشركة الرئيسي: {Fmt.Money(s.Main ?? 0m)}\n" +
                   $"إجمالي رصيد الشركة: {Fmt.Money(s.Total ?? 0m)}\n" +
                   $"آخر قراءة ناجحة: {when}";
        if (s.Total is decimal t && t <= th) text += $"\nالإجمالي عند الحد أو أقل ({Fmt.Money(th)}) — مطلوب مراجعة الشحن.";
        if (s.Stale) text += "\nالقراءة قديمة (أكثر من ٦ ساعات) — تحقّق من جلسة بتروآب.";
        return text + "\n— كود باص";
    }

    /// <summary>آخر قراءة ناجحة قبل الأخيرة — لحساب الحركة (الفرق) بين القراءتين.</summary>
    public async Task<Snapshot?> PreviousAsync(CancellationToken ct = default)
    {
        var list = await _db.PetroAppBalances.AsNoTracking()
            .Where(x => x.Ok && x.MainBalance != null).OrderByDescending(x => x.Id).Take(2).ToListAsync(ct);
        if (list.Count < 2) return null;
        var p = list[1];
        var minutes = (int)Math.Max(0, (_clock.UtcNow - p.AtUtc).TotalMinutes);
        return new Snapshot(true, p.MainBalance, p.TotalBalance, p.TotalSource, p.AtUtc, true, null, p.AtUtc, minutes);
    }

    /// <summary>آخر تعبئة سُجّلت — لربط الحركة بالتعبئة إن أمكن.</summary>
    public async Task<(int? BusId, decimal? Litres, decimal? Cost, DateTime? AtUtc)> LastFillAsync(CancellationToken ct = default)
    {
        try
        {
            var f = await _db.FuelLogs.AsNoTracking().Where(x => x.VoidedAtUtc == null)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
            if (f is null) return (null, null, null, null);
            return (f.BusId, f.Litres, f.Cost, f.Date);
        }
        catch { return (null, null, null, null); }
    }
}
