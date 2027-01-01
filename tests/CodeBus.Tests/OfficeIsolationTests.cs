using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>عزل بيانات المكاتب: كل مكتب يرى رحلاته وتذاكره وخزينته فقط، والمالك والمدير يريان الكل.</summary>
public class OfficeIsolationTests
{
    [Fact(DisplayName = "موظف مكتب آخر لا يرى الرحلة ولا يحجز عليها")]
    public async Task OtherOffice_IsDenied()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);

        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var clerk2 = ids.As(ids.Clerk2Id, "clerk2", Role.BookingClerk, ids.Office2Id);

        Assert.Null(await trips.GetDetailsAsync(ids.TripId, clerk2, default));

        var result = await booking.BookSeatAsync(
            new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب من مكتب آخر" }, clerk2);
        Assert.False(result.Succeeded);
        Assert.Equal("forbidden", result.Code);
        Assert.Contains("مكتب", result.Error);
        Assert.Equal(0, await db.Tickets.CountAsync());
    }

    [Fact(DisplayName = "قوائم الرحلات: الموظف يرى رحلات مكتبه فقط، والمالك والمدير يريان الكل")]
    public async Task TripLists_AreScoped()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));

        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        var clerk2 = ids.As(ids.Clerk2Id, "clerk2", Role.BookingClerk, ids.Office2Id);
        var manager = ids.As(ids.ManagerId, "manager", Role.Manager, ids.OfficeId);
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        var clerkTrips = await trips.SearchAsync(new TripQuery(), clerk, default);
        Assert.Single(clerkTrips);
        Assert.Equal(ids.OfficeId, clerkTrips[0].OfficeId);

        var clerk2Trips = await trips.SearchAsync(new TripQuery(), clerk2, default);
        Assert.Single(clerk2Trips);
        Assert.Equal(ids.Office2Id, clerk2Trips[0].OfficeId);

        Assert.Equal(2, (await trips.SearchAsync(new TripQuery(), manager, default)).Count);
        Assert.Equal(2, (await trips.SearchAsync(new TripQuery(), owner, default)).Count);
    }

    [Fact(DisplayName = "خزينة كل مكتب منفصلة، والإجمالي يساوي مجموع المكاتب بعد الحجز والإلغاء من مكتبين")]
    public async Task Treasury_IsPerOffice_AndTotalMatches()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);

        var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var treasury = new TreasuryService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        var clerk2 = ids.As(ids.Clerk2Id, "clerk2", Role.BookingClerk, ids.Office2Id);

        for (var seat = 1; seat <= 3; seat++)
            Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = seat, PassengerName = $"راكب قاهرة {seat}" }, clerk)).Succeeded);
        for (var seat = 1; seat <= 2; seat++)
            Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.Trip2Id, SeatNumber = seat, PassengerName = $"راكب إسكندرية {seat}" }, clerk2)).Succeeded);

        Assert.Equal(300m, (await treasury.SummaryAsync(ids.OfficeId)).Balance);
        Assert.Equal(200m, (await treasury.SummaryAsync(ids.Office2Id)).Balance);
        Assert.Equal(500m, (await treasury.SummaryAsync(null)).Balance);

        var officeTickets = await db.Tickets.Where(t => t.OfficeId == ids.OfficeId).ToListAsync();
        Assert.Equal(3, officeTickets.Count);

        var alexTicket = await db.Tickets.FirstAsync(t => t.OfficeId == ids.Office2Id);
        Assert.True((await booking.CancelTicketAsync(alexTicket.Id, "طلب الراكب", clerk2)).Succeeded);

        Assert.Equal(300m, (await treasury.SummaryAsync(ids.OfficeId)).Balance);
        Assert.Equal(100m, (await treasury.SummaryAsync(ids.Office2Id)).Balance);
        Assert.Equal(400m, (await treasury.SummaryAsync(null)).Balance);

        var byOffice = await treasury.ByOfficeAsync();
        Assert.Equal(2, byOffice.Count);
        Assert.Equal(400m, byOffice.Sum(entry => entry.Summary.Balance));
    }

    [Fact(DisplayName = "المحاسب يضيف حركة لمكتبه فقط، والحركة لا تظهر في خزينة مكتب آخر")]
    public async Task ManualEntry_StaysInOwnOffice()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var treasury = new TreasuryService(db, fixture.Clock, new AuditService(db, fixture.Clock));

        var accountant = ids.As(ids.AccountantId, "accountant", Role.Accountant, ids.OfficeId);
        Assert.True((await treasury.AddManualEntryAsync(accountant, LedgerDirection.In, 500m, "تحصيل", "تحصيل مكتب القاهرة")).Succeeded);

        Assert.Equal(500m, (await treasury.SummaryAsync(ids.OfficeId)).Balance);
        Assert.Equal(0m, (await treasury.SummaryAsync(ids.Office2Id)).Balance);
    }
}
