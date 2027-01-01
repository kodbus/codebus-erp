using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك: كل مقاعد الراكب في حجز واحد يُلغى بضغطة واحدة، وإذا اختار مقعدًا وحجز أكثر
/// تُكمل المقاعد تصاعديًا بعده.
/// </summary>
public class BookingGroupLockTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "BG", Name = "مكتب الحجز", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner4", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner4", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-BG", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000002", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-23", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip);
    }

    [Fact(DisplayName = "بيعتان منفصلتان لنفس الراكب على نفس الرحلة تُضمان في حجز واحد")]
    public async Task Same_Passenger_Sales_Join_One_Booking()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var a = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب مكرر", PassengerPhone = "01000000051", PaidCash = 370m
        }, actor);
        var b = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 6, PassengerName = "راكب مكرر", PassengerPhone = "01000000051", PaidCash = 370m
        }, actor);
        Assert.True(a.Succeeded, a.Error);
        Assert.True(b.Succeeded, b.Error);
        Assert.Equal(a.Value!.Group, b.Value!.Group);
        Assert.NotEqual(a.Value.TicketNumber, b.Value.TicketNumber);
    }

    [Fact(DisplayName = "إلغاء الحجز كله: ضغطة واحدة تُلغي المقعدين، تردّ ٧٤٠، وتحرّر الكرسيين")]
    public async Task Cancel_Booking_Cancels_All_Seats()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var a = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب حجز", PassengerPhone = "01000000052",
            PaidCash = 200m, PaidWallet = 170m
        }, actor);
        var b = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 6, PassengerName = "راكب حجز", PassengerPhone = "01000000052",
            PaidCash = 370m
        }, actor);
        Assert.True(a.Succeeded && b.Succeeded);

        var c = await booking.CancelBookingAsync(a.Value!.Id, "طلب الراكب", actor);
        Assert.True(c.Succeeded, c.Error);
        Assert.Equal(2, c.Value!.Tickets);
        Assert.Equal(740m, c.Value.Refund);

        var rows = await db.Tickets.AsNoTracking().Where(t => t.TripId == trip.Id).ToListAsync();
        Assert.All(rows, t => Assert.Equal(TicketStatus.Cancelled, t.Status));
        var seats = await db.SeatAllocations.AsNoTracking().Where(x => x.TripId == trip.Id).ToListAsync();
        Assert.Empty(seats);
        var refunds = await db.TreasuryTransactions.AsNoTracking()
            .Where(x => x.Direction == LedgerDirection.Out && x.Category == "إلغاء تذكرة").ToListAsync();
        Assert.Equal(740m, refunds.Sum(x => x.Amount));
    }

    [Fact(DisplayName = "اختيار مقعد ٥ وحجز ٣ تذاكر يُكمل ٥ ثم ٦ ثم ٧")]
    public async Task Chosen_Seat_Continues_Ascending()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        // الكرسي ٦ محجوز لراكب آخر مسبقًا، فيجب تخطيه.
        var other = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 6, PassengerName = "راكب آخر", PassengerPhone = "01000000059", PaidCash = 370m
        }, actor);
        Assert.True(other.Succeeded, other.Error);

        var r = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 3, SeatList = "5", SeatNumber = 5, PassengerName = "راكب ثلاثي", PassengerPhone = "01000000053",
            PaidCash = 1110m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        var seats = r.Value!.Select(t => t.SeatNumber).OrderBy(n => n).ToList();
        Assert.Equal(new[] { 5, 7, 8 }, seats);
    }

    [Fact(DisplayName = "لا تكفي مقاعد بعد المقعد المختار: رسالة صريحة ولا تُصدر تذاكر")]
    public async Task Not_Enough_Seats_After_Anchor()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        // آخر كرسي في الحافلة (٢٠) مع طلب ٣ تذاكر: لا يوجد بعده شيء.
        var r = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 3, SeatList = "20", SeatNumber = 20, PassengerName = "راكب أخير", PassengerPhone = "01000000054",
            PaidCash = 1110m
        }, actor);
        Assert.False(r.Succeeded);
        Assert.Equal("not_enough_seats", r.Code);
        Assert.Contains("لا تكفي المقاعد", r.Error);
    }
}
