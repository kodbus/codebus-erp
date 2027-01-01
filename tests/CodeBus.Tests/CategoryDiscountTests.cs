using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// خصم فئة العميل وقائمة أسعاره على التذكرة (البند ٣٣) + حد الخصم الأقصى على التذاكر (البند ٣٤):
/// عميل بلا فئة ⇒ لا خصم؛ ومع فئة ⇒ خصم تلقائي؛ وفوق الحد الأقصى ⇒ البيع يُرفض بطلب موافقة.
/// </summary>
public class CategoryDiscountTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, BookingService bookings, TripService trips, Actor actor, int tripId, SettingsService settings)> Setup()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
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
        var settings = new SettingsService(db);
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
        return (fx, db, bookings, trips, actor, trip.Value!.Id, settings);
    }

    [Fact(DisplayName = "عميل بلا فئة ⇒ لا خصم إطلاقًا، والسعر كامل")]
    public async Task No_category_no_discount()
    {
        var (fx, db, bookings, _, actor, tripId, _) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        db.Customers.Add(new Customer { FullName = "عميل عادي", Phone = "01000000001", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();

        Assert.Equal(0m, await bookings.CustomerDiscountPercentAsync("01000000001"));
        var sale = await bookings.BookSeatAsync(new BookSeatRequest { TripId = tripId, SeatNumber = 1, PassengerName = "عميل عادي", PassengerPhone = "01000000001", PaidAmount = 370m }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal(0m, sale.Value!.Discount);
    }

    [Fact(DisplayName = "عميل بفئة ١٠٪ ⇒ خصم تلقائي ٣٧ على تذكرة ٣٧٠")]
    public async Task Category_discount_is_applied_automatically()
    {
        var (fx, db, bookings, _, actor, tripId, _) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        var cat = new CustomerCategory { Name = "شركات", DiscountPercent = 10m, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.CustomerCategories.Add(cat);
        await db.SaveChangesAsync();
        db.Customers.Add(new Customer { FullName = "شركة النور", Phone = "01000000002", CategoryId = cat.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();

        Assert.Equal(10m, await bookings.CustomerDiscountPercentAsync("01000000002"));
        var sale = await bookings.BookSeatAsync(new BookSeatRequest { TripId = tripId, SeatNumber = 1, PassengerName = "شركة النور", PassengerPhone = "01000000002", PaidAmount = 333m }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal(37m, sale.Value!.Discount);
    }

    [Fact(DisplayName = "حد الخصم الأقصى ٥٪: طلب خصم ١٠٪ على التذكرة يُرفض بطلب موافقة")]
    public async Task Max_discount_cap_blocks_the_sale()
    {
        var (fx, db, bookings, _, actor, tripId, settings) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        await settings.SetAsync(SettingsService.SalesMaxDiscountPercent, "5");

        var blocked = await bookings.BookSeatAsync(new BookSeatRequest { TripId = tripId, SeatNumber = 1, PassengerName = "راكب", PaidAmount = 333m, Discount = 37m, DiscountReason = "عرض" }, actor);
        Assert.False(blocked.Succeeded);
        Assert.Equal("discount_over_limit", blocked.Code);

        var ok = await bookings.BookSeatAsync(new BookSeatRequest { TripId = tripId, SeatNumber = 2, PassengerName = "راكب", PaidAmount = 352m, Discount = 18m, DiscountReason = "عرض" }, actor);
        Assert.True(ok.Succeeded, ok.Error);
    }
}
