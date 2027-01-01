using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// جدول الرحلات الأسبوعي: تُضبط الحافلة والسائق والوقت مرة واحدة، ثم تُولَّد رحلات الأسبوع.
/// التوليد لا يمسّ رحلة فيها حجوزات، ولا يعيد إنشاء رحلة أُلغيت، ولا يكرّر رحلة موجودة.
/// </summary>
public sealed class ScheduleService
{
    /// <summary>أقنعة أيام الأسبوع (بتات) — الأحد = ١ … السبت = ٦٤.</summary>
    public static readonly (string Name, int Bit)[] Days =
    {
        ("الأحد", 1), ("الاثنين", 2), ("الثلاثاء", 4), ("الأربعاء", 8),
        ("الخميس", 16), ("الجمعة", 32), ("السبت", 64)
    };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly TripService _trips;

    public ScheduleService(CodeBusDbContext db, IAppClock clock, AuditService audit, TripService trips)
    {
        _db = db; _clock = clock; _audit = audit; _trips = trips;
    }

    public static int BitOf(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => 1,
        DayOfWeek.Monday => 2,
        DayOfWeek.Tuesday => 4,
        DayOfWeek.Wednesday => 8,
        DayOfWeek.Thursday => 16,
        DayOfWeek.Friday => 32,
        _ => 64
    };

    public static string DaysText(int mask)
        => string.Join(" · ", Days.Where(d => (mask & d.Bit) != 0).Select(d => d.Name));

    public async Task<IReadOnlyList<TripSchedule>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.TripSchedules.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices) q = q.Where(s => s.OfficeId == actor.OfficeId);
        return await q.OrderBy(s => s.DepartureTime).ToListAsync(ct);
    }

    public async Task<OperationResult<TripSchedule>> SaveAsync(Actor actor, TripSchedule input, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult<TripSchedule>.Fail("جدول الرحلات من صلاحية المالك أو المدير أو المحاسب.", "forbidden");
        if (string.IsNullOrWhiteSpace(input.LineName) || input.LineName.Trim().Length < 3)
            return OperationResult<TripSchedule>.Fail("اسم الخط مطلوب.", "invalid_line");
        if (!System.Text.RegularExpressions.Regex.IsMatch(input.DepartureTime ?? "", "^([01]?\\d|2[0-3]):[0-5]\\d$"))
            return OperationResult<TripSchedule>.Fail("وقت الانطلاق غير صحيح (HH:mm).", "invalid_time");
        if (input.DaysMask == 0)
            return OperationResult<TripSchedule>.Fail("اختر يومًا واحدًا على الأقل.", "invalid_days");
        if (input.BusId <= 0 || input.DriverId <= 0)
            return OperationResult<TripSchedule>.Fail("اختر الحافلة والسائق.", "invalid_vehicle");
        if (input.TicketPrice < 0) return OperationResult<TripSchedule>.Fail("سعر التذكرة غير صحيح.", "invalid_price");

        int office;
        if (actor.SeesAllOffices)
        {
            if (input.OfficeId <= 0) return OperationResult<TripSchedule>.Fail("اختر المكتب.", "office_required");
            office = input.OfficeId;
        }
        else
        {
            if (actor.OfficeId is null) return OperationResult<TripSchedule>.Fail("حسابك غير مرتبط بمكتب.", "no_office");
            office = actor.OfficeId.Value;
        }
        if (!await _db.Offices.AnyAsync(o => o.Id == office, ct))
            return OperationResult<TripSchedule>.Fail("المكتب غير موجود.", "office_not_found");

        TripSchedule entity;
        if (input.Id > 0)
        {
            var existing = await _db.TripSchedules.FirstOrDefaultAsync(s => s.Id == input.Id, ct);
            if (existing is null) return OperationResult<TripSchedule>.Fail("الجدول غير موجود.", "not_found");
            if (!actor.CanAccessOffice(existing.OfficeId)) return OperationResult<TripSchedule>.Fail("هذا الجدول لمكتب آخر.", "forbidden");
            entity = existing;
        }
        else
        {
            entity = new TripSchedule { CreatedAtUtc = _clock.UtcNow, UserId = actor.UserId };
            _db.TripSchedules.Add(entity);
        }

        entity.OfficeId = office;
        entity.Title = string.IsNullOrWhiteSpace(input.Title) ? input.LineName.Trim() : input.Title.Trim();
        entity.LineName = input.LineName.Trim();
        entity.OriginCity = (input.OriginCity ?? string.Empty).Trim();
        entity.DestinationCity = (input.DestinationCity ?? string.Empty).Trim();
        entity.DepartureTime = input.DepartureTime!.Trim();
        entity.DurationMinutes = input.DurationMinutes <= 0 ? 120 : input.DurationMinutes;
        entity.BusId = input.BusId;
        entity.DriverId = input.DriverId;
        entity.DaysMask = input.DaysMask;
        entity.SupervisorId = input.SupervisorId is > 0 ? input.SupervisorId : null;
        entity.SeatCapacity = input.SeatCapacity > 0 ? input.SeatCapacity : 0;
        entity.DriverPay = decimal.Round(input.DriverPay < 0 ? 0 : input.DriverPay, 2);
        entity.SupervisorPay = decimal.Round(input.SupervisorPay < 0 ? 0 : input.SupervisorPay, 2);
        entity.TicketPrice = decimal.Round(input.TicketPrice, 2);
        entity.IsActive = input.IsActive;

        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, input.Id > 0 ? "تعديل جدول" : "جدول جديد", "TripSchedule", entity.Id.ToString(),
            $"{entity.LineName} — {entity.DepartureTime} — {DaysText(entity.DaysMask)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<TripSchedule>.Ok(entity);
    }

    public async Task<OperationResult> ToggleAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult.Fail("تعديل الجدول من صلاحية المالك أو المدير أو المحاسب.", "forbidden");
        var schedule = await _db.TripSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null) return OperationResult.Fail("الجدول غير موجود.", "not_found");
        if (!actor.CanAccessOffice(schedule.OfficeId)) return OperationResult.Fail("هذا الجدول لمكتب آخر.", "forbidden");
        schedule.IsActive = !schedule.IsActive;
        _audit.Log(actor, schedule.IsActive ? "تشغيل جدول" : "إيقاف جدول", "TripSchedule", id.ToString(), schedule.LineName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> DeleteAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult.Fail("حذف الجدول من صلاحية المالك أو المدير أو المحاسب.", "forbidden");
        var schedule = await _db.TripSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null) return OperationResult.Fail("الجدول غير موجود.", "not_found");
        if (!actor.CanAccessOffice(schedule.OfficeId)) return OperationResult.Fail("هذا الجدول لمكتب آخر.", "forbidden");
        _db.TripSchedules.Remove(schedule);
        _audit.Log(actor, "حذف جدول", "TripSchedule", id.ToString(), schedule.LineName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>أيام الأسبوع (السبت أولًا) للتاريخ المعطى.</summary>
    public static DateTime WeekStart(DateTime cairoDate)
    {
        var fromSaturday = ((int)cairoDate.DayOfWeek + 1) % 7;
        return cairoDate.AddDays(-fromSaturday);
    }

    /// <summary>توليد رحلات الأسبوع لجدول واحد أو لكل الجداول. يعيد عدد الرحلات المنشأة.</summary>
    public async Task<OperationResult<int>> GenerateWeekAsync(Actor actor, DateTime weekStartCairo, int? scheduleId = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.CreateTrip))
            return OperationResult<int>.Fail("توليد الرحلات من صلاحية المالك أو المدير أو المحاسب.", "forbidden");

        var query = _db.TripSchedules.Where(s => s.IsActive);
        if (scheduleId is not null) query = query.Where(s => s.Id == scheduleId.Value);
        var schedules = await query.ToListAsync(ct);
        if (schedules.Count == 0) return OperationResult<int>.Ok(0);

        var created = 0;
        foreach (var schedule in schedules)
        {
            if (!actor.CanAccessOffice(schedule.OfficeId)) continue;
            for (var offset = 0; offset < 7; offset++)
            {
                var day = weekStartCairo.AddDays(offset);
                if ((schedule.DaysMask & BitOf(day.DayOfWeek)) == 0) continue;

                var existing = await _db.Trips.AsNoTracking()
                    .Where(t => t.ScheduleId == schedule.Id)
                    .Select(t => t.DepartureAtUtc).ToListAsync(ct);
                var dayStart = Fmt.FromCairo(day);
                var dayEnd = Fmt.FromCairo(day.AddDays(1));
                if (existing.Any(d => d >= dayStart && d < dayEnd)) continue;

                var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == schedule.BusId, ct);
                if (bus is null) continue;

                var result = await _trips.CreateAsync(actor, new CreateTripRequest
                {
                    LineName = schedule.LineName,
                    OriginCity = schedule.OriginCity,
                    DestinationCity = schedule.DestinationCity,
                    Date = day.ToString("yyyy-MM-dd"),
                    Time = schedule.DepartureTime,
                    BusNumber = bus.Number,
                    SeatCapacity = schedule.SeatCapacity > 0 ? schedule.SeatCapacity : bus.SeatCapacity,
                    SupervisorId = schedule.SupervisorId,
                    DriverPay = schedule.DriverPay,
                    SupervisorPay = schedule.SupervisorPay,
                    TicketPrice = schedule.TicketPrice,
                    OfficeId = schedule.OfficeId,
                    BusId = schedule.BusId,
                    DriverId = schedule.DriverId,
                    DurationMinutes = schedule.DurationMinutes
                }, ct);

                if (!result.Succeeded) continue;
                var trip = await _db.Trips.FirstOrDefaultAsync(t => t.Id == result.Value!.Id, ct);
                if (trip is not null)
                {
                    trip.ScheduleId = schedule.Id;
                    // عدد المقاعد المتفق عليه في الجدول يغلب مقاعد الحافلة (القديمة: حقل «عدد المقاعد»).
                    if (schedule.SeatCapacity > 0) trip.SeatCapacity = schedule.SeatCapacity;
                    await _db.SaveChangesAsync(ct);
                }
                created++;
            }
        }

        _audit.Log(actor, "توليد رحلات الأسبوع", "Trip", null, $"أُضيفت {created} رحلة من {schedules.Count} جدول");
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(created);
    }
}
