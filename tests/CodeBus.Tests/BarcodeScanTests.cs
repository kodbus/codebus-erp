using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣٩ (شريحة الكاشير بالباركود): كود التذكرة وكود الرحلة ورقم الفاتورة يفتحون صاحبهم،
/// والكود المجهول يرجع فراغًا بلا تخمين، ولا يرى الموظف ما يخص مكتبًا آخر.
/// </summary>
public class BarcodeScanTests
{
    [Fact(DisplayName = "المسح يفتح التذكرة والرحلة، والمجهول يرجع فراغًا")]
    public async Task Scan_Resolves_Ticket_Trip_And_Rejects_Unknown()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 5, price: 120m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var booked = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب المسح"
        }, clerk);
        Assert.True(booked.Succeeded, booked.Error);
        var ticketNumber = booked.Value!.TicketNumber;

        var scan = new BarcodeService(db);

        var byTicket = await scan.LookupAsync(clerk, "  " + ticketNumber + "  ");
        Assert.NotNull(byTicket);
        Assert.Equal("ticket", byTicket!.Kind);
        Assert.Equal(booked.Value.Id, byTicket.Id);
        Assert.Contains(ticketNumber, byTicket.Title);
        Assert.Equal("/Tickets/View/" + booked.Value.Id, byTicket.Url);

        var trip = await db.Trips.FindAsync(ids.TripId);
        var byTrip = await scan.LookupAsync(clerk, trip!.Code);
        Assert.NotNull(byTrip);
        Assert.Equal("trip", byTrip!.Kind);
        Assert.Equal(ids.TripId, byTrip.Id);

        Assert.Null(await scan.LookupAsync(clerk, "T-لا-يوجد-هذا"));
        Assert.Null(await scan.LookupAsync(clerk, ""));
        Assert.Null(await scan.LookupAsync(clerk, "x"));

        // موظف مكتب آخر لا يرى تذكرة مكتب القاهرة
        var otherClerk = new Actor(ids.Clerk2Id, "clerk2", Role.BookingClerk, null, ids.Office2Id);
        Assert.Null(await scan.LookupAsync(otherClerk, ticketNumber));
    }
}
