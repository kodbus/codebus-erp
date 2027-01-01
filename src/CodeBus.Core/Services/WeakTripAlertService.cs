using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ١٣: تنبيه الرحلة الضعيفة قبل موعدها.
/// الرحلة «ضعيفة» إذا كان إشغالها أقل من نسبة محدَّدة (٥٠٪ افتراضيًا)،
/// ويُنبَّه عليها قبل موعد انطلاقها بعدد ساعات محدَّد (٦ افتراضيًا).
/// الحدّان قابلان للتغيير من الإعدادات، ويُكتب في الشاشة أنهما افتراضيان.
/// </summary>
public class WeakTripAlertService
{
    public const string OccupancyKey = "weak_trip_occupancy_pct";
    public const string LeadHoursKey = "weak_trip_lead_hours";
    public const int DefaultOccupancyPct = 50;
    public const int DefaultLeadHours = 6;

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;
    private readonly NotificationService _notifications;

    public WeakTripAlertService(CodeBusDbContext db, SettingsService settings, IAppClock clock, NotificationService notifications)
    {
        _db = db;
        _settings = settings;
        _clock = clock;
        _notifications = notifications;
    }

    public sealed record WeakTrip(int TripId, string Label, DateTime DepartureUtc, int Sold, int Capacity, int OccupancyPct, int HoursLeft);

    public async Task<(int Pct, int Hours)> ThresholdsAsync(CancellationToken ct = default)
    {
        var pct = int.TryParse(await _settings.GetAsync(OccupancyKey, DefaultOccupancyPct.ToString(), ct), out var p) ? p : DefaultOccupancyPct;
        var hours = int.TryParse(await _settings.GetAsync(LeadHoursKey, DefaultLeadHours.ToString(), ct), out var h) ? h : DefaultLeadHours;
        return (Math.Clamp(pct, 1, 100), Math.Clamp(hours, 1, 72));
    }

    public async Task SaveThresholdsAsync(int pct, int hours, CancellationToken ct = default)
    {
        await _settings.SetAsync(OccupancyKey, Math.Clamp(pct, 1, 100).ToString(), ct);
        await _settings.SetAsync(LeadHoursKey, Math.Clamp(hours, 1, 72).ToString(), ct);
    }

    /// <summary>الرحلات القادمة داخل نافذة التنبيه وإشغالها أقل من الحدّ.</summary>
    public async Task<IReadOnlyList<WeakTrip>> FindAsync(int? officeScope, CancellationToken ct = default)
    {
        var (pct, hours) = await ThresholdsAsync(ct);
        var now = _clock.UtcNow;
        var until = now.AddHours(hours);
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.Status != TripStatus.Cancelled && t.DepartureAtUtc >= now && t.DepartureAtUtc <= until
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.Id, t.LineName, t.OriginCity, t.DestinationCity, t.DepartureAtUtc, t.SeatCapacity, t.TicketPrice, t.OfficeId })
            .ToListAsync(ct);
        if (trips.Count == 0) return Array.Empty<WeakTrip>();

        var ids = trips.Select(t => t.Id).ToList();
        var sold = await _db.Tickets.AsNoTracking()
            .Where(x => ids.Contains(x.TripId) && x.Status != TicketStatus.Cancelled)
            .GroupBy(x => x.TripId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var soldMap = sold.ToDictionary(x => x.Key, x => x.N);

        var list = new List<WeakTrip>();
        foreach (var t in trips)
        {
            var n = soldMap.TryGetValue(t.Id, out var s) ? s : 0;
            var occ = t.SeatCapacity > 0 ? (int)Math.Round(n * 100.0 / t.SeatCapacity) : 0;
            if (occ >= pct) continue;
            var label = string.IsNullOrWhiteSpace(t.LineName) ? $"{t.OriginCity} ← {t.DestinationCity}" : t.LineName!;
            var left = (int)Math.Ceiling((t.DepartureAtUtc - now).TotalHours);
            list.Add(new WeakTrip(t.Id, label, t.DepartureAtUtc, n, t.SeatCapacity, occ, left));
        }
        return list.OrderBy(t => t.DepartureUtc).ToList();
    }

    /// <summary>يقيّد تنبيهًا لكل رحلة ضعيفة مرة واحدة في اليوم (لا يزعج بتكرار).</summary>
    public async Task<int> RaiseForWeakTripsAsync(int? officeScope, CancellationToken ct = default)
    {
        var weak = await FindAsync(officeScope, ct);
        if (weak.Count == 0) return 0;
        var (pct, hours) = await ThresholdsAsync(ct);
        var dayStart = Fmt.FromCairo(Fmt.ToCairo(_clock.UtcNow).Date);
        var raised = 0;
        foreach (var t in weak)
        {
            var title = $"رحلة ضعيفة: {t.Label} — انطلاق {Fmt.DateTime12(t.DepartureUtc)}";
            var exists = await _db.OwnerNotifications.AsNoTracking()
                .AnyAsync(n => n.Kind == "weak_trip" && n.Title == title && n.AtUtc >= dayStart, ct);
            if (exists) continue;
            await _notifications.RaiseAsync("weak_trip", title,
                $"محجوز {t.Sold}/{t.Capacity} ({t.OccupancyPct}%) — أقل من الحدّ {pct}% · بقي {t.HoursLeft} ساعة · المطلوب: تسعير أو دمج أو إلغاء الرحلة",
                "trip", t.TripId, null, ct);
            raised++;
        }
        return raised;
    }
}
