using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٥ ديسمبر (251947024): لا اختيار خزنة عند البيع. الخزنة تُحدَّد آليًا:
/// خزنة مكتب محطة الصعود، وإن لم يكن للمحطة مكتب فخزنة مكتب الرحلة — وأي خزنة يرسلها العميل تُهمَل.
/// </summary>
public class BookingCashBoxTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office TripOffice, Office StationOffice,
        CashBox TripBox, CashBox StationBox, Actor Clerk, Trip Trip, Station WithOffice, Station NoOffice,
        BookingService Booking);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var tripOffice = new Office { Code = "BO", Name = "مكتب الرحلة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var stationOffice = new Office { Code = "BS", Name = "مكتب المحطة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(tripOffice, stationOffice);
        await db.SaveChangesAsync();
        var tripBox = new CashBox { OfficeId = tripOffice.Id, Name = "خزنة مكتب الرحلة", OpeningBalance = 0m, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var stationBox = new CashBox { OfficeId = stationOffice.Id, Name = "خزنة مكتب المحطة", OpeningBalance = 0m, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.CashBoxes.AddRange(tripBox, stationBox);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "boxClerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = tripOffice.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "boxClerk", Role.BookingClerk, "اختبار", tripOffice.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "boxClerk", Role.Owner, "اختبار", tripOffice.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-BX1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = tripOffice.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق", Phone = "01000000777", OfficeId = tripOffice.Id })).Value!;
        var trip = (await trips.CreateAsync(mgr, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-26", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = tripOffice.Id
        })).Value!;
        var withOffice = new Station { Name = "محطة لها مكتب", OfficeId = stationOffice.Id, IsActive = true };
        var noOffice = new Station { Name = "محطة بلا مكتب", OfficeId = null, IsActive = true };
        db.Stations.AddRange(withOffice, noOffice);
        await db.SaveChangesAsync();
        return new Fx(fx, db, tripOffice, stationOffice, tripBox, stationBox, actor, trip, withOffice, noOffice,
            new BookingService(db, fx.Clock, audit));
    }

    private static BookSeatRequest Req(Trip trip, int seat, int? boardStation, int? cashBoxId) => new()
    {
        TripId = trip.Id, SeatNumber = seat, PassengerName = "راكب الخزنة", PassengerPhone = "01000000778",
        PaidCash = 400m, BoardStationId = boardStation, CashBoxId = cashBoxId
    };

    [Fact(DisplayName = "بيع من محطة لها مكتب: المال في خزنة مكتب المحطة، وأي خزنة يرسلها العميل تُهمَل")]
    public async Task Sale_From_Station_With_Office_Uses_Station_Box()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        // العميل يرسل خزنة مكتب الرحلة صراحةً — يجب أن تُهمَل.
        var sale = await f.Booking.BookSeatAsync(Req(f.Trip, 5, f.WithOffice.Id, f.TripBox.Id), f.Clerk);
        Assert.True(sale.Succeeded, sale.Error);

        var tx = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .Where(t => t.TicketId == sale.Value!.Id && t.Direction == LedgerDirection.In).ToListAsync();
        Assert.Single(tx);
        Assert.Equal(f.StationBox.Id, tx[0].CashBoxId);
        Assert.Equal(f.StationOffice.Id, tx[0].OfficeId);
    }

    [Fact(DisplayName = "بيع من محطة بلا مكتب: المال في خزنة مكتب الرحلة")]
    public async Task Sale_From_Station_Without_Office_Uses_Trip_Box()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var sale = await f.Booking.BookSeatAsync(Req(f.Trip, 6, f.NoOffice.Id, f.StationBox.Id), f.Clerk);
        Assert.True(sale.Succeeded, sale.Error);

        var tx = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .Where(t => t.TicketId == sale.Value!.Id && t.Direction == LedgerDirection.In).ToListAsync();
        Assert.Single(tx);
        Assert.Equal(f.TripBox.Id, tx[0].CashBoxId);
        Assert.Equal(f.TripOffice.Id, tx[0].OfficeId);
    }

    [Fact(DisplayName = "بلا محطة صعود: خزنة مكتب الرحلة، ولا مسار يسمح بخزنة أخرى")]
    public async Task Sale_Without_Station_Uses_Trip_Box()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var sale = await f.Booking.BookSeatAsync(Req(f.Trip, 7, null, f.StationBox.Id), f.Clerk);
        Assert.True(sale.Succeeded, sale.Error);

        var tx = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .Where(t => t.TicketId == sale.Value!.Id && t.Direction == LedgerDirection.In).ToListAsync();
        Assert.Single(tx);
        Assert.Equal(f.TripBox.Id, tx[0].CashBoxId);
        Assert.Equal(f.TripOffice.Id, tx[0].OfficeId);
    }
}
