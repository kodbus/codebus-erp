using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>جدول الرحلات الأسبوعي: يولّد رحلات الأيام المختارة فقط، ولا يكرّر، ولا يعيد إنشاء رحلة أُلغيت.</summary>
public class ScheduleTests
{
    [Fact(DisplayName = "الجدول: يولّد أيام الأسبوع المختارة، ولا يكرّر عند إعادة التوليد، ولا يعيد الملغاة")]
    public async Task Schedule_GeneratesWeekOnce()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc)); // الاثنين
        await using var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 10, price: 100m);
        var owner = await db.Users.FirstAsync(u => u.Id == ids.OwnerId);
        var actor = ids.As(owner.Id, owner.UserName, Role.Owner);

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);
        var schedules = new ScheduleService(db, fx.Clock, audit, trips);

        // يومان فقط: السبت والأربعاء.
        var mask = ScheduleService.BitOf(DayOfWeek.Saturday) | ScheduleService.BitOf(DayOfWeek.Wednesday);
        var saved = await schedules.SaveAsync(actor, new TripSchedule
        {
            OfficeId = ids.OfficeId, Title = "جهينة ← المرج", LineName = "جهينة - المرج",
            OriginCity = "جهينة", DestinationCity = "المرج", DepartureTime = "08:00",
            DurationMinutes = 120, BusId = ids.BusId, DriverId = ids.DriverId,
            DaysMask = mask, TicketPrice = 150m, IsActive = true
        });
        Assert.True(saved.Succeeded, saved.Error);

        var weekStart = ScheduleService.WeekStart(new DateTime(2026, 12, 21));   // السبت 19-12
        var first = await schedules.GenerateWeekAsync(actor, weekStart);
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(2, first.Value);

        var generated = await db.Trips.AsNoTracking().Where(t => t.ScheduleId == saved.Value!.Id).ToListAsync();
        Assert.Equal(2, generated.Count);
        Assert.All(generated, t => Assert.Equal(150m, t.TicketPrice));

        // إعادة التوليد لا تكرّر شيئًا.
        var second = await schedules.GenerateWeekAsync(actor, weekStart);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(0, second.Value);
        Assert.Equal(2, await db.Trips.CountAsync(t => t.ScheduleId == saved.Value!.Id));

        // إلغاء رحلة منها: لا يعيد إنشاءها.
        var one = generated.First();
        one.Status = TripStatus.Cancelled;
        await db.SaveChangesAsync();
        Assert.Equal(0, (await schedules.GenerateWeekAsync(actor, weekStart)).Value);
        Assert.Equal(2, await db.Trips.CountAsync(t => t.ScheduleId == saved.Value!.Id));

        // جدول بلا أيام مرفوض، ووقت غير صحيح مرفوض.
        Assert.False((await schedules.SaveAsync(actor, new TripSchedule
        {
            OfficeId = ids.OfficeId, LineName = "خط", DepartureTime = "08:00", BusId = ids.BusId,
            DriverId = ids.DriverId, DaysMask = 0
        })).Succeeded);
        Assert.False((await schedules.SaveAsync(actor, new TripSchedule
        {
            OfficeId = ids.OfficeId, LineName = "خط", DepartureTime = "25:99", BusId = ids.BusId,
            DriverId = ids.DriverId, DaysMask = 1
        })).Succeeded);
    }
    [Fact(DisplayName = "الجدول يحمل الحقول الأحد عشر: المشرف والمقاعد وأجر السائق وأجر المشرف تُنسخ للرحلات المولّدة")]
    public async Task Schedule_Carries_Supervisor_Seats_And_Pay()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "OF", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "o", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        var bus = new Bus { Number = "812", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = now };
        var driver = new Driver { FullName = "سائق", Phone = "01000000009", OfficeId = office.Id, IsActive = true, CreatedAtUtc = now };
        var sup = new Supervisor { FullName = "مشرف", Phone = "01000000008", OfficeId = office.Id, IsActive = true, CreatedAtUtc = now };
        db.Buses.Add(bus); db.Drivers.Add(driver); db.Supervisors.Add(sup);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "o", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);
        var schedules = new ScheduleService(db, fx.Clock, audit, trips);

        var saved = await schedules.SaveAsync(actor, new TripSchedule
        {
            OfficeId = office.Id, LineName = "جهينة - المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            DepartureTime = "08:00", DurationMinutes = 120, BusId = bus.Id, DriverId = driver.Id,
            SupervisorId = sup.Id, SeatCapacity = 44, DriverPay = 300m, SupervisorPay = 120m,
            DaysMask = ScheduleService.BitOf(DayOfWeek.Saturday), TicketPrice = 150m, IsActive = true
        });
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal(sup.Id, saved.Value!.SupervisorId);
        Assert.Equal(44, saved.Value.SeatCapacity);
        Assert.Equal(300m, saved.Value.DriverPay);
        Assert.Equal(120m, saved.Value.SupervisorPay);

        var week = await schedules.GenerateWeekAsync(actor, ScheduleService.WeekStart(new DateTime(2026, 12, 21)));
        Assert.True(week.Succeeded, week.Error);
        var trip = await db.Trips.FirstAsync(t => t.ScheduleId == saved.Value.Id);
        Assert.Equal(44, trip.SeatCapacity);
        Assert.Equal(300m, trip.DriverPay);
        Assert.Equal(120m, trip.SupervisorPay);
        Assert.Equal(sup.Id, trip.SupervisorId);
    }
}
