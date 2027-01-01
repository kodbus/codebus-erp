using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تنبيه فوري للمالك عند الحركة الحساسة (أمر المالك ٢٧ ديسمبر، الفكرة ٢):
/// خصم كبير · تعديل أجرة · إلغاء بعد الطباعة · فتح خزنة. القناة داخل البرنامج (جرس) فقط،
/// ولا يُرسل أي شيء خارج البرنامج. العتبات تُقرأ من الإعدادات ويمكن تعديلها بلا نشر.
/// </summary>
public sealed class AlertService
{
    public const string DiscountPercentKey = "alert.discountPercent";
    public const decimal DefaultDiscountPercent = 20m;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;

    public AlertService(CodeBusDbContext db, IAppClock clock, SettingsService settings)
    {
        _db = db; _clock = clock; _settings = settings;
    }

    /// <summary>عتبة «الخصم الكبير» بالنسبة المئوية — من الإعدادات، والافتراضي ٢٠٪.</summary>
    public async Task<decimal> DiscountThresholdAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(DiscountPercentKey, string.Empty, ct);
        return decimal.TryParse(raw, out var v) && v > 0 ? v : DefaultDiscountPercent;
    }

    public async Task SetDiscountThresholdAsync(decimal percent, CancellationToken ct = default)
    {
        var text = percent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        await _settings.SetAsync(DiscountPercentKey, text, ct);
    }

    /// <summary>يسجّل تنبيهًا. لا يُسقط العملية الأصلية إن فشل: التنبيه إضافة لا شرط.</summary>
    public async Task RaiseAsync(string kind, string title, string detail, Actor? actor,
        string? refType = null, string? refId = null, CancellationToken ct = default)
    {
        _db.OwnerAlerts.Add(new OwnerAlert
        {
            AtUtc = _clock.UtcNow,
            Kind = kind,
            Title = title,
            Detail = detail,
            RefType = refType,
            RefId = refId,
            ActorName = actor?.UserName ?? string.Empty
        });
        await _db.SaveChangesAsync(ct);
    }

    public Task<List<OwnerAlert>> RecentAsync(int take = 50, CancellationToken ct = default) =>
        _db.OwnerAlerts.AsNoTracking().OrderByDescending(a => a.Id).Take(take).ToListAsync(ct);

    public Task<int> UnreadCountAsync(CancellationToken ct = default) =>
        _db.OwnerAlerts.CountAsync(a => !a.IsRead, ct);

    public async Task MarkAllReadAsync(CancellationToken ct = default)
    {
        var rows = await _db.OwnerAlerts.Where(a => !a.IsRead).ToListAsync(ct);
        if (rows.Count == 0) return;
        foreach (var r in rows) r.IsRead = true;
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>هل يبلغ الخصم العتبة؟ يعيد النسبة المحسوبة.</summary>
    public static decimal DiscountPercent(decimal price, decimal discount) =>
        price <= 0 ? 0 : decimal.Round(discount / price * 100m, 2);

    public static string KindLabel(string kind) => kind switch
    {
        "discount" => "خصم كبير",
        "fare" => "تعديل أجرة",
        "cancel" => "إلغاء بعد الطباعة",
        "safe" => "فتح خزنة",
        _ => "حركة حساسة"
    };
}
