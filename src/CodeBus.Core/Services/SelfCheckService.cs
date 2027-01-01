using System.Text.Json;

namespace CodeBus.Core.Services;

/// <summary>
/// الفحص الذاتي بضغطة (طلب المالك ٢٧ ديسمبر): يمرّ على شاشات النظام ويسجّل لكل شاشة (تعمل / خطأ)
/// مع رمز الحالة، ويحفظ نتيجة آخر فحص لتظهر في بطاقة «حال النظام».
/// الفحص يقرأ فقط — لا يكتب في بيانات المالك.
/// </summary>
public sealed class SelfCheckService
{
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public SelfCheckService(SettingsService settings, IAppClock clock)
    {
        _settings = settings; _clock = clock;
    }

    public sealed record Item(string Path, string Name, int Status, bool Ok, string? Error);
    public sealed record Result(DateTime AtUtc, IReadOnlyList<Item> Items)
    {
        public int Failures => Items.Count(i => !i.Ok);
        public string Summary => Failures == 0
            ? $"{Items.Count} شاشة تعمل · ٠ خطأ"
            : $"{Items.Count - Failures} شاشة تعمل · {Failures} خطأ";
    }

    /// <summary>الشاشات التي يفحصها الزر: مداخل القائمة الأساسية.</summary>
    public static readonly (string Path, string Name)[] Screens =
    {
        ("/", "لوحة التحكم"),
        ("/Trips", "الرحلات"),
        ("/Operations", "التشغيل اليومي"),
        ("/ExternalTrips", "الرحلات الخارجية"),
        ("/ExternalTrips/Create", "رحلة خارجية جديدة"),
        ("/Tickets/Search", "البيع والتذاكر"),
        ("/Routes", "الخطوط والمحطات"),
        ("/Fleet", "الأسطول"),
        ("/Fleet/Tracking", "ربط التتبع GPS"),
        ("/Fleet/MaintenanceReport", "الصيانة"),
        ("/OfficeChat", "المكاتب والتواصل"),
        ("/Treasury", "المال والخزينة"),
        ("/Accounting", "المحاسبة"),
        ("/ReportsCenter", "التقارير"),
        ("/Reports/ExtProfit", "ربحية الرحلات الخارجية"),
        ("/Employees", "الموظفون"),
        ("/Shipments", "بوليصات الشحن"),
        ("/Settings", "الإدارة والإعدادات")
    };

    public async Task<Result> SaveAsync(IReadOnlyList<Item> items, CancellationToken ct = default)
    {
        var at = _clock.UtcNow;
        var result = new Result(at, items);
        await _settings.EnsureTableAsync(ct);
        await _settings.SetAsync("selfcheck.last", $"{at:o}|{result.Summary}|{result.Failures}", ct);
        await _settings.SetAsync("selfcheck.details", JsonSerializer.Serialize(items), ct);
        return result;
    }

    public async Task<IReadOnlyList<Item>?> LastDetailsAsync(CancellationToken ct = default)
    {
        try
        {
            var raw = await _settings.GetAsync("selfcheck.details", "", ct);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return JsonSerializer.Deserialize<List<Item>>(raw);
        }
        catch { return null; }
    }
}
