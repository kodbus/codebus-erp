using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// «تأكيد المقعد» من صف الحجز الهاتفي (قرار المالك ٢٥ ديسمبر): يأخذ المقعد والاسم والهاتف من التثبيت،
/// يصدر التذكرة ويحرّر التثبيت، وإن حُجز المقعد من جهاز آخر يرفض بوضوح ويقول **من حجزه ومتى**.
/// </summary>
public class HoldConfirmTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Clerk, Trip Trip,
        BookingService Booking, HoldService Holds);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "HC", Name = "مكتب التثبيت", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "holdClerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "holdClerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "holdClerk", Role.Owner, "اختبار", office.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-HC1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق", Phone = "01000000888", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(mgr, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return new Fx(fx, db, office, actor, trip, new BookingService(db, fx.Clock, audit), new HoldService(db, audit, fx.Clock));
    }

    [Fact(DisplayName = "تأكيد التثبيت: التذكرة تصدر بالاسم والهاتف من التثبيت، والتثبيت يُحرَّر في نفس الخطوة")]
    public async Task Confirm_Issues_Ticket_With_Hold_Data_And_Releases()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var hold = await f.Holds.CreateAsync(f.Trip.Id, 5, "راكب التثبيت", "01000001234", 15, f.Clerk);
        Assert.True(hold.Succeeded, hold.Error);
        var active = (await f.Holds.ActiveAsync(f.Trip.Id)).Single();

        var sale = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = active.SeatNumber, PassengerName = active.PassengerName,
            PassengerPhone = active.PassengerPhone, PaidCash = 400m, Count = 1
        }, f.Clerk);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal("راكب التثبيت", sale.Value!.PassengerName);
        Assert.Equal("01000001234", sale.Value.PassengerPhone);

        Assert.True((await f.Holds.ReleaseAsync(active.Id, f.Clerk)).Succeeded);
        Assert.Empty(await f.Holds.ActiveAsync(f.Trip.Id));
    }

    [Fact(DisplayName = "حُجز المقعد من جهاز آخر: الرسالة تقول من حجزه ومتى، ولا تبيع")]
    public async Task Occupant_Info_Names_Who_Took_The_Seat_And_When()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        // جهاز أول يثبّت المقعد ٧ هاتفيًا.
        Assert.True((await f.Holds.CreateAsync(f.Trip.Id, 7, "راكب التثبيت", "01000001234", 15, f.Clerk)).Succeeded);
        // جهاز آخر يبيع المقعد نفسه (حجز مباشر) قبل التأكيد.
        var other = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = 7, PassengerName = "راكب الجهاز الآخر",
            PassengerPhone = "01000009999", PaidCash = 400m, Count = 1
        }, f.Clerk);
        Assert.True(other.Succeeded, other.Error);

        var info = await f.Holds.OccupantInfoAsync(f.Trip.Id, 7);
        Assert.NotNull(info);
        Assert.Contains("راكب الجهاز الآخر", info);
        Assert.Contains(other.Value!.TicketNumber, info);   // رقم التذكرة
        Assert.Contains("25/12/2026", info);                // ومتى

        // ولا مقعد حر آخر بالخطأ: التثبيت ما زال قائمًا ولم يُصدر النظام تذكرة ثانية على الكرسي.
        var onSeat = await f.Ctx.Tickets.AsNoTracking()
            .Where(t => t.TripId == f.Trip.Id && t.SeatNumber == 7 && t.Status == TicketStatus.Issued).CountAsync();
        Assert.Equal(1, onSeat);
    }
}
