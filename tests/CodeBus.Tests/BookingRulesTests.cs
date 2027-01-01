using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class BookingRulesTests
{
    private static BookingService Service(CodeBus.Core.Data.CodeBusDbContext db, TestDb fixture)
        => new(db, fixture.Clock, new AuditService(db, fixture.Clock));

    [Fact(DisplayName = "منع الحجز على كرسي خارج عدد كراسي الحافلة")]
    public async Task SeatOutOfRange_IsRejected()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);

        var result = await Service(db, fixture).BookSeatAsync(
            new BookSeatRequest { TripId = ids.TripId, SeatNumber = 11, PassengerName = "راكب تجريبي" },
            new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId));

        Assert.False(result.Succeeded);
        Assert.Equal("seat_out_of_range", result.Code);
        Assert.Contains("بين ١ و 10", result.Error);
        Assert.Equal(0, await db.Tickets.CountAsync());
    }

    [Fact(DisplayName = "منع البيع على رحلة ممتلئة، ولا تُصدر تذكرة ولا تدخل فلوس")]
    public async Task FullTrip_RefusesNewTicket()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 3, price: 80m);
        var booking = Service(db, fixture);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        foreach (var seat in new[] { 1, 2, 3 })
        {
            var ok = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = seat, PassengerName = "راكب " + seat }, clerk);
            Assert.True(ok.Succeeded, ok.Error);
        }

        var rejected = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 2, PassengerName = "راكب زائد" }, clerk);
        Assert.False(rejected.Succeeded);
        Assert.Contains(rejected.Code, new[] { "seat_taken", "trip_full" });

        Assert.Equal(3, await db.Tickets.CountAsync(t => t.TripId == ids.TripId && t.Status == TicketStatus.Issued));
        var summary = await new TreasuryService(db, fixture.Clock, new AuditService(db, fixture.Clock)).SummaryAsync();
        Assert.Equal(240m, summary.Balance);
    }

    [Fact(DisplayName = "إلغاء التذكرة يعيد الكرسي فيمكن حجزه مرة أخرى")]
    public async Task Cancel_FreesSeatForRebooking()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 5, price: 120m);
        var booking = Service(db, fixture);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var first = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 3, PassengerName = "أحمد محمد" }, clerk);
        Assert.True(first.Succeeded);

        var blocked = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 3, PassengerName = "سعيد علي" }, clerk);
        Assert.False(blocked.Succeeded);

        var cancel = await booking.CancelTicketAsync(first.Value!.Id, "طلب الراكب", clerk);
        Assert.True(cancel.Succeeded, cancel.Error);
        Assert.Equal(0, await db.SeatAllocations.CountAsync(a => a.TripId == ids.TripId));

        var again = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 3, PassengerName = "سعيد علي" }, clerk);
        Assert.True(again.Succeeded, again.Error);
        Assert.NotEqual(first.Value.TicketNumber, again.Value!.TicketNumber);
    }

    [Fact(DisplayName = "لا يُقبل إلغاء تذكرة مرتين، ولا إلغاء تذكرة رحلة مكتملة")]
    public async Task Cancel_Rules()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 5, price: 100m);
        var booking = Service(db, fixture);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var ticket = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب أول" }, clerk);
        Assert.True(ticket.Succeeded);
        Assert.True((await booking.CancelTicketAsync(ticket.Value!.Id, null, clerk)).Succeeded);

        var twice = await booking.CancelTicketAsync(ticket.Value.Id, null, clerk);
        Assert.False(twice.Succeeded);
        Assert.Equal("already_cancelled", twice.Code);

        var second = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 2, PassengerName = "راكب ثانٍ" }, clerk);
        Assert.True(second.Succeeded);

        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = new Actor(ids.OwnerId, "owner", Role.Owner, null, ids.OfficeId);
        Assert.True((await trips.ChangeStatusAsync(owner, ids.TripId, TripStatus.Completed)).Succeeded);

        var late = await booking.CancelTicketAsync(second.Value!.Id, "متأخر", clerk);
        Assert.False(late.Succeeded);
        Assert.Equal("trip_completed", late.Code);
    }

    [Fact(DisplayName = "لا حجز برحلة غير موجودة أو ملغاة، ولا باسم راكب قصير")]
    public async Task Booking_Validation()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 5, price: 100m);
        var booking = Service(db, fixture);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var missing = await booking.BookSeatAsync(new BookSeatRequest { TripId = 9999, SeatNumber = 1, PassengerName = "راكب تجريبي" }, clerk);
        Assert.Equal("trip_not_found", missing.Code);

        var shortName = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "أب" }, clerk);
        Assert.Equal("invalid_name", shortName.Code);

        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        Assert.True((await trips.ChangeStatusAsync(new Actor(ids.ManagerId, "manager", Role.Manager, null, ids.OfficeId), ids.TripId, TripStatus.Cancelled)).Succeeded);

        var closed = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب تجريبي" }, clerk);
        Assert.Equal("trip_closed", closed.Code);
        Assert.Contains("ملغاة", closed.Error);
    }

    [Fact(DisplayName = "لا يصدر تذكرة ولا حركة خزينة إذا لم يكن الكرسي متاحًا")]
    public async Task RejectedBooking_LeavesNoTrace()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 5, price: 90m);
        var booking = Service(db, fixture);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 4, PassengerName = "راكب أول" }, clerk);
        var before = await db.TreasuryTransactions.CountAsync();

        for (var i = 0; i < 5; i++)
        {
            var rejected = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 4, PassengerName = "راكب مكرر" }, clerk);
            Assert.False(rejected.Succeeded);
        }

        Assert.Equal(1, await db.Tickets.CountAsync(t => t.TripId == ids.TripId));
        Assert.Equal(before, await db.TreasuryTransactions.CountAsync());
        Assert.Equal(90m, (await new TreasuryService(db, fixture.Clock, new AuditService(db, fixture.Clock)).SummaryAsync()).Balance);
    }
}
