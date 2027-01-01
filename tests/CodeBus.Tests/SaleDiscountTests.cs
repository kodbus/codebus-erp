using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٦ ديسمبر: خانة خصم مباشرة واحدة في شاشة البيع.
/// الكوبون أُلغي من البيع (بياناته القديمة تبقى بلا استخدام)، والخصم يُوزَّع على التذاكر
/// في المطبوع والتقرير، والإجمالي الظاهر هو الصافي بعد الخصم.
/// </summary>
public class SaleDiscountTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-saledisc-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<(CodeBusDbContext Db, BookingService Bookings, SettingsService Settings, Actor Clerk, Trip Trip)>
        SetupAsync(Clock clock, decimal price = 740m)
    {
        var db = Db();
        var audit = new AuditService(db, clock);
        var settings = new SettingsService(db);
        var bookings = new BookingService(db, clock, audit);
        var office = new Office { Code = "OF", Name = "مكتب", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var clerkUser = new AppUser
        {
            UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk,
            IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = office.Id
        };
        db.Users.Add(clerkUser); await db.SaveChangesAsync();
        var clerk = new Actor(clerkUser.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);
        var trip = new Trip
        {
            Code = "T-DISC", LineName = "طهطا - رمسيس", DepartureAtUtc = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc),
            OfficeId = office.Id, SeatCapacity = 40, TicketPrice = price, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        return (db, bookings, settings, clerk, trip);
    }

    [Fact(DisplayName = "خصم ٢٠ على ٧٤٠ ⇒ صافي ٧٢٠ في التذكرة، والكوبون لم يعد يُخصم في البيع")]
    public async Task Discount_reduces_net_and_coupon_is_no_longer_applied_at_sale()
    {
        var clock = new Clock();
        var (db, bookings, _, clerk, trip) = await SetupAsync(clock);
        using var _ = db;

        // كود كوبون كان يعمل قبل القرار: الآن لا يُخصم به شيء.
        var withCoupon = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب أول", PassengerPhone = "01000000001",
            CouponCode = "SAVE20", Discount = 0m, DiscountReason = "عرض", PaidCash = 740m
        }, clerk);
        Assert.True(withCoupon.Succeeded, withCoupon.Error);
        Assert.Equal(740m, withCoupon.Value!.Price);
        Assert.Equal(0m, withCoupon.Value.Discount);
        Assert.Null(withCoupon.Value.CouponCode);

        // خانة الخصم المباشر: ٢٠ على ٧٤٠ ⇒ ٧٢٠.
        var withDiscount = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب ثانٍ", PassengerPhone = "01000000002",
            Discount = 20m,
            DiscountReason = "عرض", PaidCash = 720m
        }, clerk);
        Assert.True(withDiscount.Succeeded, withDiscount.Error);
        Assert.Equal(740m, withDiscount.Value!.Price);
        Assert.Equal(20m, withDiscount.Value.Discount);
        Assert.Equal(720m, withDiscount.Value.Price - withDiscount.Value.Discount);
    }

    [Fact(DisplayName = "خصم مجموعة ٢٠ على تذكرتين يُوزَّع بالتساوي: مجموع الخصومات ٢٠ ولا يضيع قرش")]
    public async Task Group_discount_is_split_across_tickets()
    {
        var clock = new Clock();
        var (db, bookings, _, clerk, trip) = await SetupAsync(clock);
        using var _ = db;

        var r = await bookings.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatList = "3,4", Count = 2, PassengerName = "راكب مجموعة",
            PassengerPhone = "01000000003", Discount = 20m,
            DiscountReason = "عرض", PaidCash = 1460m
        }, clerk);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(2, r.Value!.Count);
        Assert.Equal(20m, r.Value.Sum(t => t.Discount));
        Assert.All(r.Value, t => Assert.Equal(730m, t.Price - t.Discount));
    }
}
