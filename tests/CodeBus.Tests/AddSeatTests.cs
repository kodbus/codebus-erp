using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// «+ إضافة مقعد للحجز» (طلب المالك ٢٤ ديسمبر): المقعد يُضاف إلى نفس الحجز — نفس المجموعة ونفس الدَين —
/// ومدفوعه وحده يُقيَّد في الخزينة (صفر = بلا حركة)، وإلغاؤه يسترد مدفوعه وحده ويبقى باقي الحجز كما هو.
/// </summary>
public class AddSeatTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Trip Trip, BookingService Booking)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "ADD", Name = "مكتب إضافة مقعد", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "asOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "asOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-ADD", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000033", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "سوهاج ← رمسيس", OriginCity = "سوهاج", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, audit);
        return (fx, db, actor, trip, booking);
    }

    [Fact(DisplayName = "إضافة مقعد بلا دفع: نفس الحجز، الإجمالي ٧٤٠ والمتبقي ٣٧٠ والخزينة ٣٧٠ فقط")]
    public async Task Adding_an_unpaid_seat_keeps_one_booking_and_one_debt()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var first = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب الإضافة", PassengerPhone = "01000000044",
            PaidCash = 370m
        }, actor);
        Assert.True(first.Succeeded, first.Error);

        var added = await booking.AddSeatToBookingAsync(first.Value!.Id, new BookingService.AddSeatInput
        {
            SeatNumber = 2
        }, actor);
        Assert.True(added.Succeeded, added.Error);
        var seat2 = added.Value!;

        Assert.Equal(first.Value.Group ?? first.Value.TicketNumber, seat2.Group ?? seat2.TicketNumber);
        Assert.Equal("راكب الإضافة", seat2.PassengerName);
        Assert.Equal(370m, seat2.Price);
        Assert.Equal(0m, seat2.PaidAmount);
        Assert.Equal(370m, seat2.DueAmount);

        var group = await db.Tickets.AsNoTracking().Where(t => (t.Group ?? t.TicketNumber) == (first.Value.Group ?? first.Value.TicketNumber)).ToListAsync();
        Assert.Equal(2, group.Count);
        Assert.Equal(740m, group.Sum(t => t.Price - t.Discount + t.BagAmount));
        Assert.Equal(370m, group.Sum(t => t.DueAmount));

        // الخزينة: حركة واحدة بقيمة المقعد الأول — المقعد المضاف بلا دفع لا حركة له.
        var rows = await db.TreasuryTransactions.AsNoTracking().Where(t => t.Direction == LedgerDirection.In).ToListAsync();
        Assert.Single(rows);
        Assert.Equal(370m, rows[0].Amount);
    }

    [Fact(DisplayName = "تحصيل الفرق بعد إضافة المقعد: المتبقي صفر والخزينة ٧٤٠")]
    public async Task Collecting_the_difference_clears_the_group_debt()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var first = (await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب التحصيل", PaidCash = 370m
        }, actor)).Value!;
        var seat2 = (await booking.AddSeatToBookingAsync(first.Id, new BookingService.AddSeatInput { SeatNumber = 2 }, actor)).Value!;

        // تحصيل الفرق من نفس شاشة التعديل: زيادة الخانة النقدية للمقعد المضاف.
        var pay = await booking.UpdateTicketAsync(seat2.Id, seat2.PassengerName, seat2.PassengerPhone, null, null, null,
            null, null, null, null, actor, default, 370m, 0m, 0m, 0m);
        Assert.True(pay.Succeeded, pay.Error);

        var group = await db.Tickets.AsNoTracking().Where(t => (t.Group ?? t.TicketNumber) == (first.Group ?? first.TicketNumber)).ToListAsync();
        Assert.Equal(0m, group.Sum(t => t.DueAmount));
        var inn = await db.TreasuryTransactions.AsNoTracking().Where(t => t.Direction == LedgerDirection.In).ToListAsync();
        Assert.Equal(740m, inn.Sum(t => t.Amount));
    }

    [Fact(DisplayName = "إلغاء المقعد المضاف: يُسترد مدفوعه وحده ويبقى المقعد الأول")]
    public async Task Cancelling_the_added_seat_refunds_only_its_own_paid()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var first = (await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب الإلغاء", PaidCash = 370m
        }, actor)).Value!;
        var seat2 = (await booking.AddSeatToBookingAsync(first.Id, new BookingService.AddSeatInput
        {
            SeatNumber = 2, PaidCash = 370m
        }, actor)).Value!;
        var innRows = await db.TreasuryTransactions.AsNoTracking().Where(t => t.Direction == LedgerDirection.In).ToListAsync();
        Assert.Equal(740m, innRows.Sum(t => t.Amount));

        var cancel = await booking.CancelTicketAsync(seat2.Id, "اختبار إلغاء المقعد المضاف", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        var outRows = await db.TreasuryTransactions.AsNoTracking().Where(t => t.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Single(outRows);
        Assert.Equal(370m, outRows[0].Amount);
        var seat1 = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == first.Id);
        Assert.Equal(TicketStatus.Issued, seat1.Status);
        Assert.Equal(370m, seat1.PaidAmount);
        Assert.Equal(0m, seat1.DueAmount);
    }

    [Fact(DisplayName = "إضافة مقعد مدفوع جزئيًا: حركة بقيمته وحدها والمتبقي على الحجز ٢٧٠")]
    public async Task Partially_paid_added_seat_posts_only_its_paid_amount()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var first = (await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب الجزئي", PaidCash = 370m
        }, actor)).Value!;
        var seat2 = (await booking.AddSeatToBookingAsync(first.Id, new BookingService.AddSeatInput
        {
            SeatNumber = 3, PaidCash = 100m
        }, actor)).Value!;

        Assert.Equal(100m, seat2.PaidAmount);
        Assert.Equal(270m, seat2.DueAmount);
        var seat2Rows = await db.TreasuryTransactions.AsNoTracking().Where(t => t.TicketId == seat2.Id).ToListAsync();
        Assert.Single(seat2Rows);
        Assert.Equal(100m, seat2Rows[0].Amount);
    }

    [Fact(DisplayName = "لا يُضاف كرسي موجود في نفس الحجز مرتين")]
    public async Task Adding_a_seat_already_in_the_group_is_refused()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var first = (await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب التكرار", PaidCash = 370m
        }, actor)).Value!;
        var dup = await booking.AddSeatToBookingAsync(first.Id, new BookingService.AddSeatInput { SeatNumber = 5 }, actor);
        Assert.False(dup.Succeeded);
        Assert.Equal("seat_in_group", dup.Code);
    }
}
