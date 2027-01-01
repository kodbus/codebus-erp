using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٩٢ — تخطيط الحافلات والسائقين آليًا.
/// يقترح لكل رحلة تحتاج إسنادًا: حافلة وسائقًا **لا يتعارضان** مع أي رحلة أخرى في اليوم نفسه،
/// ومن مكتب الرحلة (أو بلا مكتب)، وبسعة تكفي المباع. **الاقتراح لا يُثبَّت وحده أبدًا**:
/// يُعرض للمراجعة، ولا يُكتب في قاعدة البيانات إلا بزر «تثبيت المقترح» وبإعادة فحص في لحظة التثبيت.
/// </summary>
public sealed class AutoPlanService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AutoPlanService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    /// <summary>أقل فاصل بين رحلتين لنفس السائق (دقائق) — أمر المالك: منع السائق من رحلتين متقاربتين.</summary>
    public const int MinDriverGapMinutes = 60;

    public sealed record Proposal(int TripId, string TripCode, string Line, DateTime DepartureAtUtc,
        DateTime ArrivalAtUtc, int SeatsSold, int? BusId, string? BusNumber, int? DriverId, string? DriverName,
        string Status, string? Reason);

    public sealed record PlanResult(string Date, IReadOnlyList<Proposal> Proposals, int Assigned, int Unassignable);

    private static (DateTime From, DateTime To) Window(Trip t)
    {
        var arrival = t.ArrivalAtUtc;
        if (arrival <= t.DepartureAtUtc) arrival = t.DepartureAtUtc.AddHours(2);
        return (t.DepartureAtUtc, arrival);
    }

    private static bool Clash((DateTime From, DateTime To) a, (DateTime From, DateTime To) b, int gapMinutes)
        => a.From < b.To.AddMinutes(gapMinutes) && b.From < a.To.AddMinutes(gapMinutes);

    /// <summary>يبني اقتراحًا لكل رحلة في اليوم بلا حافلة أو بلا سائق. قراءة فقط — لا يكتب شيئًا.</summary>
    public async Task<PlanResult> PlanAsync(Actor actor, string? date, CancellationToken ct = default)
    {
        var day = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(_clock.UtcNow).Date : DateTime.Parse(date!).Date;
        var from = Fmt.FromCairo(day);
        var to = Fmt.FromCairo(day.AddDays(1));

        var tripsQ = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= from && t.DepartureAtUtc < to
                                                        && t.Status == TripStatus.Scheduled);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) tripsQ = tripsQ.Where(t => t.OfficeId == oid);
        var trips = await tripsQ.OrderBy(t => t.DepartureAtUtc).ToListAsync(ct);

        var busesQ = _db.Buses.AsNoTracking().Where(b => b.IsActive);
        var driversQ = _db.Drivers.AsNoTracking().Where(d => d.IsActive);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid2)
        {
            busesQ = busesQ.Where(b => b.OfficeId == oid2 || b.OfficeId == null);
            driversQ = driversQ.Where(d => d.OfficeId == oid2 || d.OfficeId == null);
        }
        var buses = await busesQ.ToListAsync(ct);
        var drivers = await driversQ.ToListAsync(ct);

        var sold = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && trips.Select(x => x.Id).Contains(t.TripId))
            .GroupBy(t => t.TripId).Select(g => new { TripId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TripId, x => x.Count, ct);

        // إسنادات اليوم القائمة (بما فيها الرحلات المكتملة) — لا نقترح ما يتعارض معها.
        var taken = trips.Where(t => t.BusId is not null || t.DriverId is not null).ToList();
        var busBusy = new Dictionary<int, List<(DateTime, DateTime)>>();
        var driverBusy = new Dictionary<int, List<(DateTime, DateTime)>>();
        foreach (var t in taken)
        {
            var w = Window(t);
            if (t.BusId is int b) { if (!busBusy.TryGetValue(b, out var l)) busBusy[b] = l = new(); l.Add(w); }
            if (t.DriverId is int d) { if (!driverBusy.TryGetValue(d, out var l2)) driverBusy[d] = l2 = new(); l2.Add(w); }
        }

        var proposals = new List<Proposal>();
        var assigned = 0; var unassignable = 0;

        foreach (var trip in trips)
        {
            var seats = sold.GetValueOrDefault(trip.Id, 0);
            var needBus = trip.BusId is null;
            var needDriver = trip.DriverId is null;
            if (!needBus && !needDriver) continue;

            var w = Window(trip);
            Bus? pickBus = null;
            if (needBus)
            {
                pickBus = buses
                    .Where(b => b.SeatCapacity >= seats)
                    .Where(b => !busBusy.TryGetValue(b.Id, out var l) || !l.Any(x => Clash(w, x, 0)))
                    .OrderBy(b => b.SeatCapacity)          // أصغر حافلة تكفي: لا نستهلك الكبيرة بلا داعٍ
                    .ThenBy(b => b.Number, StringComparer.Ordinal)
                    .FirstOrDefault();
            }
            Driver? pickDriver = null;
            if (needDriver)
            {
                pickDriver = drivers
                    .Where(d => !driverBusy.TryGetValue(d.Id, out var l) || !l.Any(x => Clash(w, x, MinDriverGapMinutes)))
                    .OrderBy(d => d.FullName, StringComparer.Ordinal)
                    .FirstOrDefault();
            }

            string? reason = null;
            if ((needBus && pickBus is null) || (needDriver && pickDriver is null))
            {
                unassignable++;
                reason = needBus && pickBus is null
                    ? (buses.Any(b => b.SeatCapacity >= seats) ? "كل الحافلات المناسبة مشغولة في هذا الوقت." : "لا حافلة سعتها تكفي المقاعد المباعة.")
                    : $"لا سائق متاح بفاصل {MinDriverGapMinutes} دقيقة على الأقل عن رحلته السابقة.";
            }
            else assigned++;

            proposals.Add(new Proposal(trip.Id, trip.Code, trip.LineName, trip.DepartureAtUtc, w.To, seats,
                pickBus?.Id ?? trip.BusId, pickBus?.Number ?? trip.BusNumber,
                pickDriver?.Id ?? trip.DriverId, pickDriver?.FullName ?? (trip.DriverId is null ? null : "—"),
                reason is null ? "مقترح" : "لا يوجد مقترح", reason));

            // احجز الوقت في الجولة نفسها حتى لا يُقترح نفس السائق/الحافلة لرحلتين متقاربتين.
            if (pickBus is not null) { if (!busBusy.TryGetValue(pickBus.Id, out var l)) busBusy[pickBus.Id] = l = new(); l.Add(w); }
            if (pickDriver is not null) { if (!driverBusy.TryGetValue(pickDriver.Id, out var l2)) driverBusy[pickDriver.Id] = l2 = new(); l2.Add(w); }
        }

        return new PlanResult(day.ToString("yyyy-MM-dd"), proposals, assigned, unassignable);
    }

    /// <summary>تثبيت مقترح واحد بيد المستخدم — يعيد الفحص في اللحظة نفسها ويرفض أي تعارض جديد.</summary>
    public async Task<OperationResult> ApplyAsync(Actor actor, int tripId, int? busId, int? driverId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult.Fail("إسناد الحافلات والسائقين من صلاحية المالك أو المدير.", "forbidden");
        var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return OperationResult.Fail("الرحلة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(trip.OfficeId)) return OperationResult.Fail("هذه الرحلة لمكتب آخر.", "forbidden");
        if (trip.Status != TripStatus.Scheduled) return OperationResult.Fail("لا إسناد لرحلة ليست مجدولة.", "trip_not_scheduled");

        var day = Fmt.ToCairo(trip.DepartureAtUtc).Date;
        var from = Fmt.FromCairo(day);
        var to = Fmt.FromCairo(day.AddDays(1));
        var sameDay = await _db.Trips.AsNoTracking()
            .Where(t => t.Id != trip.Id && t.DepartureAtUtc >= from && t.DepartureAtUtc < to
                        && t.Status != TripStatus.Cancelled)
            .ToListAsync(ct);
        var w = Window(trip);

        if (busId is int bid)
        {
            var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bid, ct);
            if (bus is null) return OperationResult.Fail("الحافلة غير موجودة.", "bus_not_found");
            if (!bus.IsActive) return OperationResult.Fail("الحافلة موقوفة.", "bus_inactive");
            var seats = await _db.Tickets.CountAsync(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued, ct);
            if (bus.SeatCapacity < seats)
                return OperationResult.Fail($"سعة الحافلة {bus.SeatCapacity} والمباع {seats}.", "capacity_below_sold");
            var clash = sameDay.FirstOrDefault(t => t.BusId == bid && Clash(w, Window(t), 0));
            if (clash is not null)
                return OperationResult.Fail($"الحافلة مشغولة في رحلة {clash.Code} في نفس الوقت.", "bus_conflict");
            trip.BusId = bid;
            trip.BusNumber = bus.Number;
        }
        if (driverId is int did)
        {
            var driver = await _db.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.Id == did, ct);
            if (driver is null) return OperationResult.Fail("السائق غير موجود.", "driver_not_found");
            if (!driver.IsActive) return OperationResult.Fail("السائق موقوف.", "driver_inactive");
            if (!actor.SeesAllOffices && driver.OfficeId is int dOffice && !actor.CanAccessOffice(dOffice))
                return OperationResult.Fail("هذا السائق يتبع مكتبًا آخر.", "driver_other_office");
            var clash = sameDay.FirstOrDefault(t => t.DriverId == did && Clash(w, Window(t), MinDriverGapMinutes));
            if (clash is not null)
                return OperationResult.Fail($"السائق على رحلة {clash.Code} بفاصل أقل من {MinDriverGapMinutes} دقيقة.", "driver_conflict");
            trip.DriverId = did;
        }

        _audit.Log(actor, "إسناد آلي (تثبيت مقترح)", "Trip", trip.Id.ToString(),
            $"{trip.Code}: حافلة {(trip.BusNumber ?? "—")} · سائق {(driverId is null ? "—" : "رقم " + driverId)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
