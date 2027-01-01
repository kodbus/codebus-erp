using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// لوحة حركة تشغيل اليوم (طلب المالك ٢٤ ديسمبر): مؤشرات سريعة + جدول رحلات اليوم بكل ما يحتاجه المشرف
/// ليتخذ القرار من مكان واحد: الميعاد والخط والمركبة والسائق والمضيف والإشغال والحالة، وإجراءات لكل رحلة.
/// </summary>
public sealed class OperationsService
{
    private readonly CodeBusDbContext _db;
    private readonly TripService _trips;
    private readonly IAppClock _clock;

    public OperationsService(CodeBusDbContext db, TripService trips, IAppClock clock)
    {
        _db = db; _trips = trips; _clock = clock;
    }

    public sealed record Indicators(int Trips, int MissingCrew, int NeedsDecision, int Tickets, decimal Sales, int Departed, int Cancelled)
    {
        /// <summary>البند ٦٢: إشغال اليوم = المقاعد المبيعة ÷ سعة رحلات اليوم (٠ إن لا سعة).</summary>
        public int SeatsSold { get; init; }
        public int SeatsCapacity { get; init; }
        public int OccupancyPercent => SeatsCapacity > 0 ? (int)Math.Round(SeatsSold * 100m / SeatsCapacity, MidpointRounding.AwayFromZero) : 0;
    }

    public sealed record TripRow(
        int Id, DateTime DepartureAtUtc, string LineName, string BusNumber, string? DriverName, string? SupervisorName,
        int Sold, int Capacity, string Status, string Group, bool MissingCrew, bool NeedsDecision, decimal Sales)
    {
        /// <summary>آخر إشارة GPS وصلت من جهاز الحافلة عبر eTrack — كما نقرأها، بلا اختراع حقل.</summary>
        public DateTime? LastSignalUtc { get; init; }
        public int? SpeedKmh { get; init; }
        public int? Battery { get; init; }
        /// <summary>صامتة: مضى على آخر إشارة أكثر من ٤٠ دقيقة (أو لا إشارة أصلًا) والرحلة لم تُغلق.</summary>
        public bool Silent { get; init; }
        /// <summary>شحنات على هذه الرحلة عليها مشكلة مسجَّلة.</summary>
        public int ShipmentProblems { get; init; }
    }

    public sealed record Board(Indicators Indicators, IReadOnlyList<TripRow> Rows, string Date);

    /// <summary>وردية مركبة في يوم: الرحلة وسائقها وميعادها، وهل تتعارض مع وردية أخرى لنفس المركبة.</summary>
    public sealed record VehicleShift(string BusNumber, string? DriverName, string Line, DateTime DepartureAtUtc,
        DateTime ArrivalAtUtc, int TripId, string Status, bool Conflict);

    /// <summary>وردية سائق في يوم: المركبة وخطها وميعادها، وهل تتعارض مع وردية أخرى لنفس السائق.</summary>
    public sealed record DriverShift(string DriverName, string? BusNumber, string Line, DateTime DepartureAtUtc,
        DateTime ArrivalAtUtc, int TripId, string Status, bool Conflict);

    /// <summary>جدول تشغيل المركبات والسائقين ليوم واحد (البند ١٩): ورديات كل مركبة وسائق، والمتاح، والتعارضات.</summary>
    public sealed record Roster(IReadOnlyList<VehicleShift> Vehicles, IReadOnlyList<DriverShift> Drivers,
        IReadOnlyList<string> IdleVehicles, IReadOnlyList<string> IdleDrivers, int Conflicts, string Date);

    public async Task<Roster> RosterAsync(Actor actor, string? date, CancellationToken ct = default)
    {
        var cairoNow = Fmt.ToCairo(_clock.UtcNow);
        var day = string.IsNullOrWhiteSpace(date) ? cairoNow.Date : DateTime.Parse(date!).Date;
        var from = Fmt.FromCairo(day);
        var to = Fmt.FromCairo(day.AddDays(1));

        var tripsQuery = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= from && t.DepartureAtUtc < to);
        if (!actor.SeesAllOffices && actor.OfficeId is int officeId)
            tripsQuery = tripsQuery.Where(t => t.OfficeId == officeId);
        var trips = await tripsQuery.OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);

        var driversQ = _db.Drivers.AsNoTracking().Where(d => d.IsActive);
        var busesQ = _db.Buses.AsNoTracking().Where(b => b.IsActive);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid2)
        {
            driversQ = driversQ.Where(d => d.OfficeId == oid2);
        }
        var drivers = await driversQ.Select(d => new { d.Id, d.FullName }).ToListAsync(ct);
        var buses = await busesQ.Select(b => new { b.Id, b.Number }).ToListAsync(ct);
        var driverMap = drivers.ToDictionary(d => d.Id, d => d.FullName);
        var busMap = buses.ToDictionary(b => b.Id, b => b.Number);

        // نافذة الوردية: من الانطلاق حتى الوصول (وإن لم يُسجَّل وصول نقدّره بساعتين).
        static (DateTime from, DateTime to) Window(Trip t)
        {
            var a = t.ArrivalAtUtc;
            if (a <= t.DepartureAtUtc) a = t.DepartureAtUtc.AddHours(2);
            return (t.DepartureAtUtc, a);
        }
        static bool Overlap((DateTime from, DateTime to) x, (DateTime from, DateTime to) y) => x.from < y.to && y.from < x.to;

        var live = trips.Where(t => t.Status != TripStatus.Cancelled).ToList();

        bool BusClash(Trip t) => t.BusId is int bid
            && live.Any(o => o.Id != t.Id && o.BusId == bid && Overlap(Window(t), Window(o)));
        bool DriverClash(Trip t) => t.DriverId is int did
            && live.Any(o => o.Id != t.Id && o.DriverId == did && Overlap(Window(t), Window(o)));

        var vehicles = live.Where(t => t.BusId is not null)
            .Select(t => new VehicleShift(
                busMap.TryGetValue(t.BusId!.Value, out var bn) ? bn : (string.IsNullOrWhiteSpace(t.BusNumber) ? "—" : t.BusNumber),
                t.DriverId is int d1 && driverMap.TryGetValue(d1, out var dn1) ? dn1 : null,
                t.LineName, t.DepartureAtUtc, Window(t).to, t.Id, t.Status.Ar(), BusClash(t)))
            .ToList();

        var driverShifts = live.Where(t => t.DriverId is not null)
            .Select(t => new DriverShift(
                driverMap.TryGetValue(t.DriverId!.Value, out var dn2) ? dn2 : "—",
                t.BusId is int b3 && busMap.TryGetValue(b3, out var bn3) ? bn3 : null,
                t.LineName, t.DepartureAtUtc, Window(t).to, t.Id, t.Status.Ar(), DriverClash(t)))
            .ToList();

        var busyBuses = live.Where(t => t.BusId is not null).Select(t => t.BusId!.Value).ToHashSet();
        var busyDrivers = live.Where(t => t.DriverId is not null).Select(t => t.DriverId!.Value).ToHashSet();
        var idleVehicles = buses.Where(b => !busyBuses.Contains(b.Id)).Select(b => b.Number).OrderBy(x => x).ToList();
        var idleDrivers = drivers.Where(d => !busyDrivers.Contains(d.Id)).Select(d => d.FullName).OrderBy(x => x).ToList();
        // التعارض يُحسب زوجًا واحدًا لكل اجتماع موعدين (مركبة أو سائق)، لا مرة لكل صف.
        var conflicts = 0;
        for (var i = 0; i < live.Count; i++)
        for (var j = i + 1; j < live.Count; j++)
        {
            var a = live[i]; var c = live[j];
            if (!Overlap(Window(a), Window(c))) continue;
            var sameBus = a.BusId is not null && a.BusId == c.BusId;
            var sameDriver = a.DriverId is not null && a.DriverId == c.DriverId;
            if (sameBus || sameDriver) conflicts++;
        }

        return new Roster(vehicles, driverShifts, idleVehicles, idleDrivers, conflicts, day.ToString("yyyy-MM-dd"));
    }

    public async Task<Board> TodayAsync(Actor actor, string? date, CancellationToken ct = default)
    {
        var cairoNow = Fmt.ToCairo(_clock.UtcNow);
        var day = string.IsNullOrWhiteSpace(date) ? cairoNow.Date : DateTime.Parse(date!).Date;
        var from = Fmt.FromCairo(day);
        var to = Fmt.FromCairo(day.AddDays(1));

        var tripsQuery = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= from && t.DepartureAtUtc < to);
        if (!actor.SeesAllOffices && actor.OfficeId is int officeId)
            tripsQuery = tripsQuery.Where(t => t.OfficeId == officeId);
        var trips = await tripsQuery.OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);

        var ids = trips.Select(t => t.Id).ToList();
        var sold = await _trips.SoldCountsAsync(ids, ct);

        var drivers = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToListAsync(ct);
        var buses = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number, b.SeatCapacity }).ToListAsync(ct);
        var driverMap = drivers.ToDictionary(d => d.Id, d => d.FullName);
        var busMap = buses.ToDictionary(b => b.Id, b => b.Number);
        var capacityMap = buses.ToDictionary(b => b.Id, b => b.SeatCapacity);

        var tickets = ids.Count == 0
            ? new List<Ticket>()
            : await _db.Tickets.AsNoTracking()
                .Where(t => ids.Contains(t.TripId) && t.Status == TicketStatus.Issued)
                .Select(t => new Ticket { Id = t.Id, TripId = t.TripId, Price = t.Price, Status = t.Status })
                .ToListAsync(ct);
        var salesByTrip = tickets.GroupBy(t => t.TripId).ToDictionary(g => g.Key, g => g.Sum(t => t.Price));

        // لوحة التشغيل الحية (أمر المالك ٣٠ ديسمبر): ما نقرأه فعلًا من eTrack — وقت الإشارة والسرعة والبطارية.
        var devices = await _db.TrackingDevices.AsNoTracking()
            .Where(d => d.IsActive)
            .Select(d => new { d.BusNumber, d.GpsTimeUtc, d.SpeedKmh, d.Battery, d.LastSyncUtc })
            .ToListAsync(ct);
        var deviceByBus = devices.Where(d => !string.IsNullOrWhiteSpace(d.BusNumber))
            .GroupBy(d => (d.BusNumber ?? string.Empty).Trim())
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.GpsTimeUtc ?? x.LastSyncUtc ?? DateTime.MinValue).First());
        // مشاكل الشحن على رحلات اليوم.
        var problemCounts = await _db.Shipments.AsNoTracking()
            .Where(sh => sh.TripId != null && sh.Status == "problem" && sh.VoidedAtUtc == null)
            .GroupBy(sh => sh.TripId!.Value)
            .Select(g => new { TripId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var problemsByTrip = problemCounts.ToDictionary(x => x.TripId, x => x.Count);
        var nowUtc = _clock.UtcNow;

        var rows = new List<TripRow>();
        foreach (var t in trips)
        {
            var missingCrew = t.BusId is null || t.DriverId is null;
            // يحتاج قرارًا: بلا مركبة أو سائق، أو مضى ميعاده وما زال «مجدولة»، أو ملغاة وعليها تذاكر سارية.
            var needsDecision = missingCrew
                || (t.Status == TripStatus.Scheduled && t.DepartureAtUtc < _clock.UtcNow)
                || (t.Status == TripStatus.Cancelled && (sold.TryGetValue(t.Id, out var s0) ? s0 : 0) > 0);
            var busNumber = t.BusId is int bid && busMap.TryGetValue(bid, out var bn) ? bn : (string.IsNullOrWhiteSpace(t.BusNumber) ? "—" : t.BusNumber);
            rows.Add(new TripRow(
                t.Id, t.DepartureAtUtc, t.LineName,
                busNumber,
                t.DriverId is int did && driverMap.TryGetValue(did, out var dn) ? dn : null,
                t.SupervisorName,
                sold.TryGetValue(t.Id, out var sc) ? sc : 0,
                t.BusId is int b2 && capacityMap.TryGetValue(b2, out var cap) ? cap : 0,
                t.Status.Ar(),
                "—",
                missingCrew, needsDecision,
                salesByTrip.TryGetValue(t.Id, out var sl) ? decimal.Round(sl, 2) : 0m)
            {
                LastSignalUtc = busNumber is not null && deviceByBus.TryGetValue(busNumber, out var dev)
                    ? (dev.GpsTimeUtc ?? dev.LastSyncUtc) : null,
                SpeedKmh = busNumber is not null && deviceByBus.TryGetValue(busNumber, out var dev2) ? dev2.SpeedKmh : null,
                Battery = busNumber is not null && deviceByBus.TryGetValue(busNumber, out var dev3) ? dev3.Battery : null,
                ShipmentProblems = problemsByTrip.TryGetValue(t.Id, out var pc) ? pc : 0
            });
            // الصمت يُحسب بعد بناء السطر: لا إشارة، أو آخر إشارة أقدم من ٤٠ دقيقة، والرحلة لم تنتهِ ولم تُلغَ.
            if (rows[^1].Status != TripStatus.Completed.Ar() && rows[^1].Status != TripStatus.Cancelled.Ar())
            {
                var last = rows[^1].LastSignalUtc;
                var silent = last is null || (nowUtc - last.Value).TotalMinutes >= 40;
                rows[^1] = rows[^1] with { Silent = silent };
            }
        }

        var todayTickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= from && t.IssuedAtUtc < to && t.Status == TicketStatus.Issued
                        && (actor.SeesAllOffices || t.OfficeId == (actor.OfficeId ?? 0)))
            .Select(t => t.Price).ToListAsync(ct);

        var indicators = new Indicators(
            rows.Count,
            rows.Count(r => r.MissingCrew),
            rows.Count(r => r.NeedsDecision),
            todayTickets.Count,
            decimal.Round(todayTickets.Sum(), 2),
            rows.Count(r => r.Status == TripStatus.Departed.Ar()),
            rows.Count(r => r.Status == TripStatus.Cancelled.Ar()))
        {
            SeatsSold = rows.Sum(r => r.Sold),
            SeatsCapacity = rows.Sum(r => r.Capacity)
        };

        return new Board(indicators, rows, day.ToString("yyyy-MM-dd"));
    }
}
