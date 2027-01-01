using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إعلان المحطة التالية وتنبيه الراكب قبل محطته بعشر دقائق مع رقم مقعده.
/// يقرأ خط سير الرحلة (المحطات الوسيطة بأوقاتها) وموعد الانطلاق والوصول، ويحسب لكل محطة موعدها،
/// ثم يعرف المحطة التالية الآن، وركابها (باسم كل راكب ورقمه ومقعده) لتنبيههم برسالة مستقلة.
/// قراءة فقط: لا يُرسل شيئًا من نفسه، ولا يغيّر أي بيانات.
/// </summary>
public sealed class NextStationService
{
    /// <summary>الدقائق التي يُنبَّه فيها الراكب قبل محطته.</summary>
    public const int AlertMinutes = 10;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public NextStationService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    /// <summary>محطة في خط الرحلة بموعدها المتوقع.</summary>
    public sealed record StationEta(string Name, DateTime? AtUtc, bool IsOrigin, bool IsDestination, int AlightCount);

    /// <summary>راكب ينزل في المحطة التالية: الاسم والمقعد والهاتف ورقم التذكرة.</summary>
    public sealed record WaitingPassenger(string Name, int Seat, string? Phone, string TicketNumber, string? StationName);

    /// <summary>حالة إعلان المحطة: المحطات بمواعيدها، والمحطة التالية، وركابها، وهل حان التنبيه.</summary>
    public sealed record StationBoard(int TripId, string TripCode, string Line, DateTime DepartureUtc,
        IReadOnlyList<StationEta> Stations, StationEta? Next, IReadOnlyList<WaitingPassenger> Alighting,
        IReadOnlyList<WaitingPassenger> NoStation, int MinutesToNext, bool AlertDue, string? Note);

    public async Task<StationBoard?> BoardAsync(Actor actor, int tripId, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return null;
        if (!actor.CanAccessOffice(trip.OfficeId)) return null;

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.TripId == tripId && t.Status == TicketStatus.Issued)
            .OrderBy(t => t.SeatNumber).ToListAsync(ct);
        var stationNames = await _db.Stations.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var byStation = tickets.Where(t => t.AlightStationId is not null)
            .GroupBy(t => t.AlightStationId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        // خط السير: الانطلاق، ثم المحطات الوسيطة بأوقاتها، ثم الوصول.
        var cairoDep = Fmt.ToCairo(trip.DepartureAtUtc);
        var cairoArr = Fmt.ToCairo(trip.ArrivalAtUtc);
        var list = new List<StationEta>
        {
            new(trip.OriginCity, trip.DepartureAtUtc, true, false, 0)
        };
        foreach (var (name, time) in TripService.IntermediateOf(trip.IntermediateStationsJson))
        {
            DateTime? at = null;
            if (!string.IsNullOrWhiteSpace(time) && TimeSpan.TryParse(time, out var ts))
                at = Fmt.FromCairo(cairoDep.Date.Add(ts));
            var id = stationNames.FirstOrDefault(kv => string.Equals(kv.Value?.Trim(), name.Trim(), StringComparison.Ordinal)).Key;
            var count = id > 0 && byStation.TryGetValue(id, out var lst) ? lst.Count : 0;
            list.Add(new StationEta(name, at, false, false, count));
        }
        list.Add(new StationEta(trip.DestinationCity, trip.ArrivalAtUtc, false, true,
            tickets.Count(t => t.AlightStationId is null)));

        var now = _clock.UtcNow;
        // المحطة التالية: أول محطة موعدها لم يمضِ بعد (وإن لم يكن لها وقت نأخذ التالية بوقت).
        var next = list.Skip(1).FirstOrDefault(s => s.AtUtc is null || s.AtUtc >= now)
                   ?? list.Last();

        var alight = new List<WaitingPassenger>();
        var targetId = stationNames.FirstOrDefault(kv =>
            string.Equals(kv.Value?.Trim(), next.Name.Trim(), StringComparison.Ordinal)).Key;
        if (targetId > 0 && byStation.TryGetValue(targetId, out var going))
            alight.AddRange(going.Select(t => new WaitingPassenger(t.PassengerName, t.SeatNumber,
                t.PassengerPhone, t.TicketNumber, next.Name)));

        var noStation = tickets.Where(t => t.AlightStationId is null)
            .Select(t => new WaitingPassenger(t.PassengerName, t.SeatNumber, t.PassengerPhone, t.TicketNumber, null))
            .ToList();

        var minutes = next.AtUtc is null ? -1 : (int)Math.Round((next.AtUtc.Value - now).TotalMinutes);
        var due = minutes >= 0 && minutes <= AlertMinutes;
        var note = next.AtUtc is null
            ? "المحطة التالية بلا وقت مسجَّل في خط الرحلة — يُعلن اسمها ويُنبَّه ركابها عند اقتراب الوصول."
            : due ? $"باقٍ {minutes} دقيقة على {next.Name} — حان تنبيه ركابها." : $"باقٍ {minutes} دقيقة على {next.Name}.";

        return new StationBoard(trip.Id, trip.Code, trip.LineName, trip.DepartureAtUtc, list, next,
            alight, noStation, minutes, due, note);
    }
}
