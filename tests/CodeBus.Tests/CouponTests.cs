using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class CouponTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-coupon-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task Percent_coupon_discounts_and_stopped_coupon_is_rejected()
    {
        using var db = Db();
        var svc = new CouponService(db, new SettingsService(db), new Clock());
        var (ok, msg) = await svc.SaveAsync(0, "SAVE20", "percent", 20m, null, null, 0, null, 1);
        Assert.True(ok, msg);

        var quote = await svc.QuoteAsync("SAVE20", 500m, 0m);
        Assert.Null(quote.Error);
        Assert.Equal(100m, quote.Discount);

        var row = (await svc.ListAsync()).Single();
        await svc.ToggleAsync(row.Id);
        var stopped = await svc.QuoteAsync("SAVE20", 500m, 0m);
        Assert.NotNull(stopped.Error);
        Assert.Contains("موقوف", stopped.Error!);
    }

    [Fact]
    public async Task Coupon_never_exceeds_the_discount_cap_and_never_makes_price_negative()
    {
        using var db = Db();
        var settings = new SettingsService(db);
        await settings.SetAsync(SettingsService.SalesMaxDiscountPercent, "10");
        var svc = new CouponService(db, settings, new Clock());
        await svc.SaveAsync(0, "HALF", "percent", 50m, null, null, 0, null, 1);

        var quote = await svc.QuoteAsync("HALF", 500m, 0m);
        Assert.Equal(50m, quote.Discount);   // ١٠٪ سقف = ٥٠، لا ٢٥٠

        await svc.SaveAsync(0, "BIG", "amount", 1000m, null, null, 0, null, 1);
        var big = await svc.QuoteAsync("BIG", 500m, 0m);
        Assert.True(big.Discount <= 500m);
    }

    [Fact]
    public async Task Coupons_are_not_stacked_and_the_higher_wins()
    {
        using var db = Db();
        var svc = new CouponService(db, new SettingsService(db), new Clock());
        await svc.SaveAsync(0, "TEN", "amount", 10m, null, null, 0, null, 1);
        var q = await svc.QuoteAsync("TEN", 500m, 60m);   // خصم قائم ٦٠ أعلى من الكوبون ١٠
        Assert.Equal(60m, q.Discount);
    }

    [Fact]
    public async Task Expired_or_exhausted_coupon_is_rejected()
    {
        using var db = Db();
        var svc = new CouponService(db, new SettingsService(db), new Clock());
        await svc.SaveAsync(0, "OLD", "amount", 50m, "2026-01-01", "2026-02-01", 0, null, 1);
        var expired = await svc.QuoteAsync("OLD", 500m, 0m);
        Assert.Contains("انتهت", expired.Error!);

        await svc.SaveAsync(0, "ONE", "amount", 50m, null, null, 1, null, 1);
        var coupon = await db.Coupons.SingleAsync(c => c.Code == "ONE");
        var office = new Office { Code = "Z", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var user = new AppUser { UserName = "u", FullName = "مستخدم", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(user); await db.SaveChangesAsync();
        var trip = new Trip { Code = "T-C1", LineName = "خط", DepartureAtUtc = new DateTime(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc), OfficeId = office.Id, SeatCapacity = 50, CreatedAtUtc = DateTime.UtcNow };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket { TicketNumber = "C-1", TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب", Price = 100m, PaidAmount = 100m, OfficeId = office.Id, IssuedByUserId = user.Id, IssuedAtUtc = DateTime.UtcNow, Status = TicketStatus.Issued, CouponCode = "ONE", CouponDiscount = 50m });
        await db.SaveChangesAsync();
        var used = await svc.QuoteAsync("ONE", 500m, 0m);
        Assert.Contains("استُنفد", used.Error!);
    }
}
