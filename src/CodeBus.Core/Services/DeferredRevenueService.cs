using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٦٠: إيراد مقدم حتى قيام الرحلة.
/// **مطفأ افتراضيًا**: ما دام مطفأً لا يُضاف حساب 2030 ولا يتغيّر أي ترحيل — السلوك الحالي كما هو.
/// عند التفعيل: بيع التذكرة يقيّد دائن 2030 بدل 4010، وترحيل الإيراد عند قيام الرحلة ينقل المبلغ إلى 4010
/// بمركز تكلفة الحافلة. التذاكر المبيعة قبل التفعيل لا تُمسّ.
/// </summary>
public sealed class DeferredRevenueService
{
    public const string EnabledKey = "accounting.deferred_ticket_revenue";
    public const string DeferredAccount = "2030";
    public const string DeferredAccountName = "إيراد مقدم — رحلات لم تقم";
    public const string SourceType = "deferred-recognition";

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public DeferredRevenueService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public async Task<bool> EnabledAsync(CancellationToken ct = default) =>
        (await _settings.GetAsync(EnabledKey, "0", ct)) == "1";

    /// <summary>الحساب لا يُضاف إلى الدليل إلا لحظة التفعيل.</summary>
    public async Task<bool> EnsureAccountAsync(CancellationToken ct = default)
    {
        var exists = await _db.Accounts.AnyAsync(a => a.Code == DeferredAccount, ct);
        if (exists) return false;
        _db.Accounts.Add(new Account
        {
            Code = DeferredAccount,
            Name = DeferredAccountName,
            Type = "liab",
            Nature = "cr",
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow
        });
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>تفعيل/إطفاء. التفعيل يُنشئ حساب 2030 إن لم يكن موجودًا؛ الإطفاء لا يحذف الحساب (قد تكون له أرصدة).</summary>
    public async Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        await _settings.SetAsync(EnabledKey, enabled ? "1" : "0", ct);
        if (enabled) await EnsureAccountAsync(ct);
    }

    public sealed record RecognitionResult(int Trips, int Entries, decimal Total);

    /// <summary>عدد الرحلات التي قامت وفيها مبالغ لم تُرحَّل بعد.</summary>
    public async Task<int> PendingTripsAsync(CancellationToken ct = default)
    {
        if (!await EnabledAsync(ct)) return 0;
        var done = await _db.JournalEntries.AsNoTracking()
            .Where(j => j.SourceType == SourceType).Select(j => j.SourceId).ToListAsync(ct);
        var doneIds = done.Where(x => x != null).Select(x => x!).ToHashSet();
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc <= _clock.UtcNow && t.Status != TripStatus.Cancelled)
            .Select(t => new { t.Id, t.Code, t.BusNumber }).ToListAsync(ct);
        return trips.Count(t => !doneIds.Contains(t.Id.ToString()));
    }

    /// <summary>
    /// ترحيل إيراد الرحلات التي قامت: لكل رحلة، مدين 2030 / دائن 4010 بمقدار صافي ما بيع عليها،
    /// بمركز تكلفة الحافلة. لا يُرحَّل مرتين (مفتاح المصدر = رقم الرحلة).
    /// </summary>
    public async Task<RecognitionResult> RecognizeDepartedAsync(string? actorName, CancellationToken ct = default)
    {
        if (!await EnabledAsync(ct)) return new RecognitionResult(0, 0, 0m);
        await EnsureAccountAsync(ct);

        var done = await _db.JournalEntries.AsNoTracking()
            .Where(j => j.SourceType == SourceType).Select(j => j.SourceId).ToListAsync(ct);
        var doneIds = done.Where(x => x != null).Select(x => x!).ToHashSet();

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc <= _clock.UtcNow && t.Status != TripStatus.Cancelled)
            .ToListAsync(ct);

        var entries = 0;
        var total = 0m;
        var today = _clock.UtcNow.AddHours(2).ToString("yyyy-MM-dd");
        foreach (var trip in trips)
        {
            if (doneIds.Contains(trip.Id.ToString())) continue;
            // SQLite لا يجمع decimal داخل الاستعلام — الجمع على العميل.
            var amounts = await _db.Tickets.AsNoTracking()
                .Where(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued)
                .Select(t => t.PaidAmount).ToListAsync(ct);
            var paid = amounts.Sum();
            if (paid <= 0m) continue;

            var entry = new JournalEntry
            {
                EntryDate = today,
                CreatedAtUtc = _clock.UtcNow,
                Memo = $"ترحيل إيراد مقدم — رحلة {trip.Code}",
                SourceType = SourceType,
                SourceId = trip.Id.ToString(),
                OfficeId = trip.OfficeId,
                CreatedBy = actorName ?? "النظام",
                Reference = trip.Code,
                CostCenter = trip.BusNumber
            };
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync(ct);
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = DeferredAccount, Debit = paid, Credit = 0m, Memo = entry.Memo });
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "4010", Debit = 0m, Credit = paid, Memo = entry.Memo });
            await _db.SaveChangesAsync(ct);
            entries++;
            total += paid;
        }
        return new RecognitionResult(trips.Count, entries, total);
    }
}
