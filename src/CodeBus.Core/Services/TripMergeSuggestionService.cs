using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// اقتراح دمج الرحلات الضعيفة (طلب main ٢٧ ديسمبر): رحلتان على نفس الخط في نفس اليوم
/// كلتاهما إشغالها أقل من الحدّ، وبينهما أقل من ساعات قليلة، ومجموع الركاب يتسع في حافلة واحدة
/// ⇒ يُقترح دمجهما لتوفير حافلة وسائق. **اقتراح فقط**: لا دمج تلقائي ولا حجز ولا إلغاء،
/// والقرار للمالك. يعتمد على إشغال حقيقي من التذاكر غير الملغاة.
/// </summary>
public sealed class TripMergeSuggestionService
{
    public const int DefaultDaysAhead = 7;
    public const int DefaultMaxGapHours = 3;

    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public TripMergeSuggestionService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    /// <summary>اقتراح دمج: رحلتان ومعهما أرقامهما الفعلية.</summary>
    public sealed record Suggestion(
        int OfficeId, string LineName, string Day, int TripAId, string TripACode, DateTime ADepartureUtc,
        int ASold, int ACapacity, int TripBId, string TripBCode, DateTime BDepartureUtc, int BSold, int BCapacity)
    {
        public int Combined => ASold + BSold;
        public int Capacity => Math.Max(ACapacity, BCapacity);
        public int OccupancyPct => Capacity > 0 ? (int)Math.Round(Combined * 100.0 / Capacity) : 0;
        public int SavedSeats => Math.Min(ACapacity, BCapacity) - ASold - BSold;
    }

    public async Task<int> ThresholdPctAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(WeakTripAlertService.OccupancyKey, WeakTripAlertService.DefaultOccupancyPct.ToString(), ct);
        return int.TryParse(raw, out var p) ? Math.Clamp(p, 1, 100) : WeakTripAlertService.DefaultOccupancyPct;
    }

    public async Task<IReadOnlyList<Suggestion>> FindAsync(int? officeScope, int daysAhead = DefaultDaysAhead,
        int maxGapHours = DefaultMaxGapHours, CancellationToken ct = default)
    {
        var pct = await ThresholdPctAsync(ct);
        var now = _clock.UtcNow;
        var until = now.AddDays(Math.Clamp(daysAhead, 1, 60));

        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc >= now && t.DepartureAtUtc <= until
                        && (officeScope == null || t.OfficeId == officeScope))
            .Select(t => new { t.Id, t.Code, t.LineName, t.OriginCity, t.DestinationCity, t.DepartureAtUtc, t.SeatCapacity, t.OfficeId })
            .ToListAsync(ct);
        if (trips.Count < 2) return Array.Empty<Suggestion>();

        var ids = trips.Select(t => t.Id).ToList();
        var sold = await _db.Tickets.AsNoTracking()
            .Where(x => ids.Contains(x.TripId) && x.Status != TicketStatus.Cancelled)
            .GroupBy(x => x.TripId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var soldMap = sold.ToDictionary(x => x.Key, x => x.N);

        int SoldOf(int id) => soldMap.TryGetValue(id, out var n) ? n : 0;
        bool Weak(int soldN, int cap) => cap > 0 && soldN * 100.0 / cap < pct;

        var list = new List<Suggestion>();
        var gap = TimeSpan.FromHours(Math.Clamp(maxGapHours, 1, 12));

        foreach (var group in trips.GroupBy(t => new
                 {
                     t.OfficeId,
                     Line = (t.LineName ?? string.Empty).Trim(),
                     Day = Fmt.ToCairo(t.DepartureAtUtc).Date
                 }).Where(g => g.Key.Line.Length > 0))
        {
            var ordered = group.OrderBy(t => t.DepartureAtUtc).ToList();
            for (var i = 0; i < ordered.Count - 1; i++)
            {
                var a = ordered[i];
                var sa = SoldOf(a.Id);
                if (!Weak(sa, a.SeatCapacity)) continue;
                for (var j = i + 1; j < ordered.Count; j++)
                {
                    var b = ordered[j];
                    if (b.DepartureAtUtc - a.DepartureAtUtc > gap) break;
                    var sb = SoldOf(b.Id);
                    if (!Weak(sb, b.SeatCapacity)) continue;
                    // الدمج لا معنى له إن لم يتسع الركاب في حافلة واحدة.
                    if (sa + sb > Math.Max(a.SeatCapacity, b.SeatCapacity)) continue;
                    list.Add(new Suggestion(a.OfficeId, group.Key.Line, group.Key.Day.ToString("yyyy-MM-dd"),
                        a.Id, a.Code ?? string.Empty, a.DepartureAtUtc, sa, a.SeatCapacity,
                        b.Id, b.Code ?? string.Empty, b.DepartureAtUtc, sb, b.SeatCapacity));
                    break;   // كل رحلة تُقترح مرة واحدة في أفضل زوج لها
                }
            }
        }

        return list.OrderBy(s => s.ADepartureUtc).ToList();
    }
}
