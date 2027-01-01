using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// بيع في مكتب وتحصيل في خزنة مكتب آخر (طلب المالك ٢٤ ديسمبر): المال يُقيَّد في الخزنة المختارة ومكتبها،
/// ويصل إشعار واحد لحساب ذلك المكتب — ولا إشعار إن كانت الخزنة لمكتب البائع.
/// </summary>
public class CrossOfficeCashBoxTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Trip Trip, CashBox SellerBox, CashBox OtherBox, Office Other)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var seller = new Office { Code = "SW", Name = "مكتب سوهاج", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "GN", Name = "مكتب جهينة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(seller, other);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "coOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var otherClerk = new AppUser { UserName = "gnClerk", FullName = "موظف جهينة", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = other.Id };
        db.Users.AddRange(owner, otherClerk);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "coOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var boxes = new CashBoxService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sellerBox = (await boxes.CreateAsync(actor, seller.Id, "خزنة سوهاج", 0m, null, default)).Value!;
        var otherBox = (await boxes.CreateAsync(actor, other.Id, "خزنة جهينة", 0m, null, default)).Value!;
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-CO", SeatCapacity = 20, BusType = "مكيفة", OfficeId = seller.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000011", OfficeId = seller.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "سوهاج ← رمسيس", OriginCity = "سوهاج", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = seller.Id
        })).Value!;
        return (fx, db, actor, trip, sellerBox, otherBox, other);
    }

    [Fact(DisplayName = "أمر المالك ٢٥ ديسمبر: خزنة يرسلها العميل تُهمَل — المال في خزنة مكتب الرحلة")]
    public async Task Chosen_Box_Is_Ignored_And_Money_Goes_To_Trip_Office_Box()
    {
        var (fx, db, actor, trip, sellerBox, otherBox, other) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var result = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب عابر", PassengerPhone = "01000000012",
            PaidCash = 370m, CashBoxId = otherBox.Id
        }, actor);
        Assert.True(result.Succeeded, result.Error);

        var movement = await db.TreasuryTransactions.AsNoTracking().SingleAsync(t => t.TicketId == result.Value!.Id);
        Assert.Equal(trip.OfficeId, movement.OfficeId);   // مكتب الرحلة لا مكتب الخزنة المرسلة
        Assert.Equal(sellerBox.Id, movement.CashBoxId);
        Assert.NotEqual(otherBox.Id, movement.CashBoxId);
        Assert.Equal(370m, movement.Amount);
    }

    [Fact(DisplayName = "لا إشعار «تم اختيار خزنتك» بعد إلغاء اختيار الخزنة")]
    public async Task No_Notification_For_Chosen_Box_Any_More()
    {
        var (fx, db, actor, trip, sellerBox, otherBox, other) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var result = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 4, PassengerName = "راكب آخر", PassengerPhone = "01000000013",
            PaidCash = 370m, CashBoxId = otherBox.Id
        }, actor);
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(await db.UserNotifications.ToListAsync());
    }

    [Fact(DisplayName = "القيد على حساب خزنة مكتب الرحلة لا حساب مكتب الخزنة المرسلة")]
    public async Task Journal_Uses_Trip_Office_Cash_Account()
    {
        var (fx, db, actor, trip, sellerBox, otherBox, other) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var result = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب ثالث", PassengerPhone = "01000000014",
            PaidCash = 370m, CashBoxId = otherBox.Id
        }, actor);
        Assert.True(result.Succeeded, result.Error);

        var entry = await db.JournalEntries.AsNoTracking().OrderByDescending(e => e.Id).FirstOrDefaultAsync();
        Assert.NotNull(entry);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry!.Id).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(trip.OfficeId) && l.Debit == 370m);
        Assert.DoesNotContain(lines, l => l.AccountCode == AccountingService.OfficeCashCode(other.Id));
    }
}
