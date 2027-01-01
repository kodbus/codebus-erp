using System.Text.Json;
using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// رسوم الإلغاء والتغيير وسياسة عدم الحضور (طلب المالك ٢٤ ديسمبر): شرائح بالساعات قبل الانطلاق،
/// لكل شريحة نسبة رسم من ٢٠٪ إلى ١٠٠٪ قابلة للضبط. بلا شرائح مضبوطة = لا رسم (السلوك الحالي كما هو).
/// </summary>
public sealed class RefundPolicyService
{
    public const string TiersKey = "cancel.tiers";
    public const string NoShowKey = "cancel.noShowPolicy";

    /// <summary>مفتاح تفعيل سياسة عدم الحضور (مطفأ افتراضيًا): بلا تفعيل لا تُطبَّق السياسة على أي تذكرة.</summary>
    public const string NoShowEnabledKey = "cancel.noShowEnabled";

    /// <summary>
    /// مفتاح شرائح رسوم الإلغاء (أمر المالك ٣٠ ديسمبر) — **مطفأ افتراضيًا**:
    /// ما دام مطفأً يُرد كامل المدفوع بلا أي رسم، ولو كانت الشرائح محفوظة. لا يُفعَّل إلا من المالك.
    /// </summary>
    public const string TiersEnabledKey = "cancel.tiersEnabled";

    private readonly SettingsService _settings;
    private readonly CodeBusDbContext _db;

    public RefundPolicyService(SettingsService settings, CodeBusDbContext db)
    {
        _settings = settings; _db = db;
    }

    public sealed record Tier(int Hours, int Percent);
    public sealed record Policy(IReadOnlyList<Tier> Tiers, string NoShow, bool NoShowEnabled = false, bool TiersEnabled = false)
    {
        /// <summary>الشرائح الفعّالة: فارغة ما دام المفتاح مطفأً، فيعود الإلغاء إلى ردّ كامل المبلغ.</summary>
        public IReadOnlyList<Tier> ActiveTiers => TiersEnabled ? Tiers : Array.Empty<Tier>();
    }

    public static string NoShowName(string value) => value switch
    {
        "forfeit" => "لا يُرد شيء (يُحتجز كامل المبلغ)",
        "half" => "يُرد النصف",
        "refund" => "يُرد كامل المبلغ",
        _ => "لا يُرد شيء (يُحتجز كامل المبلغ)"
    };

    public async Task<Policy> LoadAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(TiersKey, "", ct);
        var noShow = await _settings.GetAsync(NoShowKey, "forfeit", ct);
        var noShowEnabled = (await _settings.GetAsync(NoShowEnabledKey, "0", ct)) == "1";
        var tiersEnabled = (await _settings.GetAsync(TiersEnabledKey, "0", ct)) == "1";
        var tiers = new List<Tier>();
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<Tier>>(raw);
                if (parsed is not null) tiers = parsed.Where(t => t.Hours >= 0 && t.Percent is >= 0 and <= 100)
                    .OrderByDescending(t => t.Hours).ToList();
            }
            catch { /* إعداد تالف = بلا شرائح، فلا رسم */ }
        }
        return new Policy(tiers, noShow, noShowEnabled, tiersEnabled);
    }

    public async Task SaveAsync(IReadOnlyList<Tier> tiers, string noShow, bool noShowEnabled = false, CancellationToken ct = default)
        => await SaveAsync(tiers, noShow, noShowEnabled, null, ct);

    /// <summary>حفظ السياسة مع مفتاح الشرائح: null يعني أبقِ المفتاح على حاله.</summary>
    public async Task SaveAsync(IReadOnlyList<Tier> tiers, string noShow, bool noShowEnabled, bool? tiersEnabled,
        CancellationToken ct = default)
    {
        var clean = tiers.Where(t => t.Hours >= 0 && t.Percent is >= 0 and <= 100)
            .OrderByDescending(t => t.Hours).ToList();
        await _settings.SetAsync(TiersKey, JsonSerializer.Serialize(clean), ct);
        await _settings.SetAsync(NoShowKey, string.IsNullOrWhiteSpace(noShow) ? "forfeit" : noShow, ct);
        await _settings.SetAsync(NoShowEnabledKey, noShowEnabled ? "1" : "0", ct);
        if (tiersEnabled is bool te) await _settings.SetAsync(TiersEnabledKey, te ? "1" : "0", ct);
    }

    /// <summary>
    /// نسبة الرسم عند الإلغاء: الشريحة التي يغطيها المتبقي من الوقت — أي أكبر عدد ساعات لا يتجاوز
    /// المتبقي قبل الانطلاق. مثال: شرائح ٤٨/٢٠ و٢٤/٥٠ و٦/٧٥ و٠/١٠٠ — إلغاء قبل ٣٠ ساعة يقع في
    /// شريحة ٢٤ → ٥٠٪، وقبل ١٠ ساعات في شريحة ٦ → ٧٥٪، وقبل ٧٢ ساعة في شريحة ٤٨ → ٢٠٪.
    /// </summary>
    public static int FeePercentFor(IReadOnlyList<Tier> tiers, TimeSpan beforeDeparture)
    {
        if (tiers.Count == 0) return 0;
        var hours = beforeDeparture.TotalHours;
        if (hours < 0) hours = 0;
        // الشريحة التي يقع فيها المتبقي: أكبر عدد ساعات لا يتجاوز المتبقي (وإن تجاوز المتبقي كل الشرائح فالكبرى).
        var ordered = tiers.OrderBy(t => t.Hours).ToList();
        var match = ordered.Where(t => t.Hours <= hours).OrderByDescending(t => t.Hours).FirstOrDefault();
        return (match ?? ordered.First()).Percent;
    }

    public async Task<int> FeePercentForTicketAsync(int ticketId, DateTime cancelledAtUtc, CancellationToken ct = default)
    {
        var policy = await LoadAsync(ct);
        if (!policy.TiersEnabled || policy.Tiers.Count == 0) return 0;
        var trip = await _db.Tickets.AsNoTracking().Where(t => t.Id == ticketId)
            .Join(_db.Trips.AsNoTracking(), t => t.TripId, tr => tr.Id, (t, tr) => new { tr.DepartureAtUtc })
            .FirstOrDefaultAsync(ct);
        if (trip is null) return 0;
        return FeePercentFor(policy.Tiers, trip.DepartureAtUtc - cancelledAtUtc);
    }
}
