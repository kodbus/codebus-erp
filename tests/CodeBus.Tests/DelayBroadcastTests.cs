using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تأخير الرحلة من نافذة إبلاغ الركاب: يعدّل الموعد المخزَّن نفسه (مصدر واحد للبيانات)،
/// ويحفظ الموعد السابق على التذاكر الصادرة مع مَن غيّره، ويُسجَّل في التدقيق، ويُرفض على رحلة انتهى موعدها.
/// </summary>
public class DelayBroadcastTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, TripService trips, Trip trip, Actor owner, Actor clerk)> SetupAsync(DateTime nowUtc)
    {
        var fx = new TestDb(nowUtc);
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var clerkActor = new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(ownerActor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(ownerActor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = office.Id })).Value!;
        var trips = new TripService(db, fx.Clock, audit);
        var created = await trips.CreateAsync(ownerActor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-23", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            SeatCapacity = 50, TicketPrice = 370m, OfficeId = office.Id
        });
        Assert.True(created.Succeeded, created.Error);
        var trip = created.Value!;
        return (fx, db, trips, trip, ownerActor, clerkActor);
    }

    [Fact(DisplayName = "تأخير الرحلة: الموعد المخزَّن يتغيّر، والتذكرة تحفظ الموعد السابق ومَن غيّره، ويُسجَّل في التدقيق")]
    public async Task Delay_Shifts_StoredDeparture_And_StampsTickets()
    {
        var (fx, db, trips, trip, owner, clerk) = await SetupAsync(new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var _db = db;

        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var booked = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 1, PassengerName = "حجاج", PassengerPhone = "01025032878" }, clerk);
        Assert.True(booked.Succeeded);

        var before = trip.DepartureAtUtc;
        var arrivalBefore = trip.ArrivalAtUtc;

        var result = await trips.DelayAsync(owner, trip.Id, 120);
        Assert.True(result.Succeeded);
        Assert.Equal(before, result.Value!.PreviousUtc);
        Assert.Equal(before.AddMinutes(120), result.Value!.NextUtc);

        var saved = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Equal(before.AddMinutes(120), saved.DepartureAtUtc);
        Assert.Equal(arrivalBefore.AddMinutes(120), saved.ArrivalAtUtc);

        var ticket = await db.Tickets.AsNoTracking().FirstAsync(t => t.TripId == trip.Id);
        Assert.Equal(before, ticket.PreviousDepartureAtUtc);
        Assert.Equal("owner", ticket.ScheduleChangedBy);
        Assert.NotNull(ticket.ScheduleChangedAtUtc);

        var log = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Action == "تأخير رحلة" && a.EntityId == trip.Id.ToString());
        Assert.NotNull(log);
        Assert.Contains("120", log!.Details);
    }

    [Fact(DisplayName = "تأخير الرحلة: يُرفض على رحلة انتهى موعدها، ويُرفض لموظف بلا صلاحية تعديل الموعد")]
    public async Task Delay_Rejects_Departed_And_Forbidden()
    {
        var (fx, db, trips, trip, owner, clerk) = await SetupAsync(new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var _db = db;

        var forbidden = await trips.DelayAsync(clerk, trip.Id, 30);
        Assert.False(forbidden.Succeeded);
        Assert.Equal("forbidden", forbidden.Code);

        // نُقدّم الساعة إلى ما بعد الانطلاق (20:00 القاهرة = 18:00 UTC).
        var late = new TestDb(new DateTime(2026, 12, 23, 19, 0, 0, DateTimeKind.Utc));
        await using var _late = late;
        await using var db2 = await late.CreateAsync();
        var owner2 = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = late.Clock.UtcNow };
        db2.Users.Add(owner2);
        var office2 = new Office { Code = "OF2", Name = "مكتب", IsActive = true, CreatedAtUtc = late.Clock.UtcNow };
        db2.Offices.Add(office2);
        await db2.SaveChangesAsync();
        var trip2 = new Trip
        {
            Code = "T-DEP", LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            DepartureAtUtc = new DateTime(2026, 12, 23, 18, 0, 0, DateTimeKind.Utc),
            ArrivalAtUtc = new DateTime(2026, 12, 23, 21, 0, 0, DateTimeKind.Utc),
            SeatCapacity = 50, TicketPrice = 370m, OfficeId = office2.Id, Status = TripStatus.Scheduled,
            CreatedAtUtc = late.Clock.UtcNow
        };
        db2.Trips.Add(trip2);
        await db2.SaveChangesAsync();
        var trips2 = new TripService(db2, late.Clock, new AuditService(db2, late.Clock));
        var departed = await trips2.DelayAsync(new Actor(owner2.Id, "owner", Role.Owner, "اختبار"), trip2.Id, 30);
        Assert.False(departed.Succeeded);
        Assert.Equal("trip_departed", departed.Code);
    }
}
