using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الدفع الجزئي: المدفوع يدخل الخزينة فقط، والمتبقي يُسجَّل ويُسدَّد لاحقًا، ولا سداد أكبر من المتبقي.</summary>
public class PartialPaymentTests
{
    [Fact(DisplayName = "التذكرة: دفع جزئي 100 من 370 ← متبقٍ 270، ثم سداد 270 ← المتبقي صفر والخزينة 370")]
    public async Task Ticket_PartialThenSettle()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var driver = new Driver { FullName = "احمد صالح", Phone = "01028548121", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus); db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bookings = new BookingService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var trip = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا - سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
            Date = "2026-12-25", Time = "08:00", TicketPrice = 370m,
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id, DurationMinutes = 120
        });
        Assert.True(trip.Succeeded, trip.Error);

        var before = await treasury.BalanceAsync(office.Id);

        // دفع أكبر من السعر مرفوض
        Assert.False((await bookings.BookSeatAsync(new BookSeatRequest { TripId = trip.Value!.Id, SeatNumber = 1, PassengerName = "حمدي احمد", PaidAmount = 500m }, actor)).Succeeded);

        var partial = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Value!.Id, SeatNumber = 1, PassengerName = "حمدي احمد", PaidAmount = 100m
        }, actor);
        Assert.True(partial.Succeeded, partial.Error);
        Assert.Equal(100m, partial.Value!.PaidAmount);
        Assert.Equal(270m, partial.Value!.DueAmount);
        Assert.Equal(100m, await treasury.BalanceAsync(office.Id) - before);

        // سداد أكبر من المتبقي مرفوض
        Assert.False((await bookings.SettleAsync(actor, partial.Value!.Id, 300m)).Succeeded);

        var settled = await bookings.SettleAsync(actor, partial.Value!.Id, 270m);
        Assert.True(settled.Succeeded, settled.Error);
        Assert.Equal(0m, settled.Value!.DueAmount);
        Assert.Equal(370m, await treasury.BalanceAsync(office.Id) - before);

        // لا متبقٍ بعد السداد
        Assert.False((await bookings.SettleAsync(actor, partial.Value!.Id, 10m)).Succeeded);
    }
}
