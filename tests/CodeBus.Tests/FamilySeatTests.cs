using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مقاعد العائلات/النساء (أمر المالك ٢٥ ديسمبر): الخيار **مطفأ افتراضيًا** فلا يمسّ أي رحلة،
/// وعند تفعيله لا تُباع المقاعد المحددة إلا بتأشيرة عائلة/سيدة، وإطفاؤه يعيدها للبيع بلا مساس بالتذاكر.
/// </summary>
public class FamilySeatTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Actor, Trip Trip, BookingService Book);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "FS1", Name = "مكتب عائلات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "fsOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "fsOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "FS-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var trip = new Trip
        {
            Code = "R-FS-001", LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = fx.Clock.UtcNow.AddDays(3), ArrivalAtUtc = fx.Clock.UtcNow.AddDays(3).AddHours(3),
            BusNumber = bus.Number, BusId = bus.Id, SeatCapacity = 20, TicketPrice = 300m,
            Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return new Fx(fx, db, actor, trip, new BookingService(db, fx.Clock, audit));
    }

    private static BookSeatRequest Request(int tripId, int seat, bool forFamily = false) => new()
    {
        TripId = tripId, SeatNumber = seat, PassengerName = "راكب الاختبار", ForFamily = forFamily, PaidAmount = 300m
    };

    [Fact(DisplayName = "الخيار مطفأ افتراضيًا: كل المقاعد تُباع عاديًا")]
    public async Task Off_By_Default_Sells_Normally()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        Assert.False(f.Trip.FamilySeatsEnabled);
        var r = await f.Book.BookSeatAsync(Request(f.Trip.Id, 1), f.Actor);
        Assert.True(r.Succeeded, r.Error);
    }

    [Fact(DisplayName = "بعد التفعيل: المقعد المحجوز يُرفض بلا تأشيرة عائلة، ويُقبل بها، وغير المحجوز يُباع عاديًا")]
    public async Task Reserved_Seat_Needs_Family_Ticket()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var set = await new FamilySeatService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock))
            .SetAsync(f.Actor, f.Trip.Id, true, "1,2");
        Assert.True(set.Succeeded, set.Error);

        var refused = await f.Book.BookSeatAsync(Request(f.Trip.Id, 1), f.Actor);
        Assert.False(refused.Succeeded);
        Assert.Equal("family_seat", refused.Code);

        var accepted = await f.Book.BookSeatAsync(Request(f.Trip.Id, 1, forFamily: true), f.Actor);
        Assert.True(accepted.Succeeded, accepted.Error);

        var normalSeat = await f.Book.BookSeatAsync(Request(f.Trip.Id, 5), f.Actor);
        Assert.True(normalSeat.Succeeded, normalSeat.Error);
    }

    [Fact(DisplayName = "لا يُحجز مقعد مباع، والإطفاء يعيد المقاعد للبيع بلا مساس بالتذاكر")]
    public async Task Cannot_Reserve_Sold_Seat_And_Off_Restores_Sales()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        Assert.True((await f.Book.BookSeatAsync(Request(f.Trip.Id, 3), f.Actor)).Succeeded);

        var svc = new FamilySeatService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock));
        var bad = await svc.SetAsync(f.Actor, f.Trip.Id, true, "3,4");
        Assert.False(bad.Succeeded);
        Assert.Equal("seat_sold", bad.Code);

        Assert.True((await svc.SetAsync(f.Actor, f.Trip.Id, true, "1,2")).Succeeded);
        Assert.True((await svc.SetAsync(f.Actor, f.Trip.Id, false, null)).Succeeded);
        var after = await f.Ctx.Trips.AsNoTracking().SingleAsync(t => t.Id == f.Trip.Id);
        Assert.False(after.FamilySeatsEnabled);
        Assert.Null(after.FamilySeats);
        var sold = await f.Ctx.SeatAllocations.AsNoTracking().CountAsync(a => a.TripId == f.Trip.Id);
        Assert.Equal(1, sold);
        Assert.True((await f.Book.BookSeatAsync(Request(f.Trip.Id, 1), f.Actor)).Succeeded);
    }
}
