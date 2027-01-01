using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٥ ديسمبر: أي بيع من محطة لها مكتب خاص بها يُنسب بكامله — التذكرة والخزنة والقيد —
/// إلى مكتب تلك المحطة (مثل «جسر السويس»). المحطة التي لا مكتب لها تبقى على مكتب الرحلة كما هي اليوم.
/// </summary>
public class StationOfficeTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office TripOffice, Office StationOffice,
        Actor Clerk, Trip Trip, int LinkedStationId, int FreeStationId, BookingService Booking);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var tripOffice = new Office { Code = "SO", Name = "مكتب الرحلة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var stationOffice = new Office { Code = "SB", Name = "مكتب جسر السويس", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(tripOffice, stationOffice);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerkSO", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = tripOffice.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "clerkSO", Role.Owner, "اختبار", tripOffice.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-SO1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = tripOffice.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000666", OfficeId = tripOffice.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "رمسيس ← جسر السويس", OriginCity = "رمسيس", DestinationCity = "جسر السويس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = tripOffice.Id
        })).Value!;

        var linked = new Station { Name = "جسر السويس", Governorate = "القاهرة", Order = 8, OfficeId = stationOffice.Id, IsActive = true };
        var unlinked = new Station { Name = "الترعة", Governorate = "القاهرة", Order = 5, IsActive = true };
        db.Stations.AddRange(linked, unlinked);
        await db.SaveChangesAsync();

        return new Fx(fx, db, tripOffice, stationOffice, actor, trip, linked.Id, unlinked.Id,
            new BookingService(db, fx.Clock, audit));
    }

    private static BookSeatRequest Sale(Fx f, int stationId, int seat) => new()
    {
        TripId = f.Trip.Id, Count = 1, SeatNumber = seat, PassengerName = "راكب المحطة", PassengerPhone = "01000000777",
        PaidCash = 400m, BoardStationId = stationId
    };

    [Fact(DisplayName = "بيع من محطة «جسر السويس»: التذكرة والحصيلة والقيد كلها على مكتب جسر السويس")]
    public async Task Sale_From_Linked_Station_Goes_To_Station_Office()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var sale = await f.Booking.BookSeatAsync(Sale(f, f.LinkedStationId, 3), f.Clerk);
        Assert.True(sale.Succeeded, sale.Error);
        var ticket = sale.Value!;

        Assert.Equal(f.StationOffice.Id, ticket.OfficeId);
        var row = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .SingleAsync(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.In);
        Assert.Equal(400m, row.Amount);
        Assert.Equal(f.StationOffice.Id, row.OfficeId);
        Assert.NotEqual(f.TripOffice.Id, row.OfficeId);

        var entry = await f.Ctx.JournalEntries.AsNoTracking()
            .FirstAsync(e => e.SourceType == "treasury" && e.SourceId == row.Id.ToString());
        Assert.Equal(f.StationOffice.Id, entry.OfficeId);
        var lines = await f.Ctx.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(f.StationOffice.Id) && l.Debit == 400m);
        Assert.DoesNotContain(lines, l => l.AccountCode == AccountingService.OfficeCashCode(f.TripOffice.Id));
    }

    [Fact(DisplayName = "بيع من محطة بلا مكتب: يبقى على مكتب الرحلة كما هو اليوم")]
    public async Task Sale_From_Unlinked_Station_Keeps_Trip_Office()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var sale = await f.Booking.BookSeatAsync(Sale(f, f.FreeStationId, 4), f.Clerk);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal(f.TripOffice.Id, sale.Value!.OfficeId);
        var row = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .SingleAsync(m => m.TicketId == sale.Value!.Id && m.Direction == LedgerDirection.In);
        Assert.Equal(f.TripOffice.Id, row.OfficeId);
    }
}
