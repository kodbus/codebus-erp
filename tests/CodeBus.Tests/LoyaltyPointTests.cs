using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// نقاط الراكب (قرار المالك ٢٥ ديسمبر): نقطة لكل تذكرة مدفوعة، لا نقاط لمجانية أو غير مدفوعة،
/// الإلغاء يعكس النقاط مرة واحدة، و١٠ نقاط = كوبون خصم ٥٪ لمرة واحدة.
/// </summary>
public class LoyaltyPointTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Actor, Ticket Ticket, LoyaltyService Svc);

    private static async Task<Fx> SetupAsync(decimal paid = 300m, string phone = "01000000999", bool free = false)
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "LY1", Name = "مكتب نقاط", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "lyOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "lyOwner", Role.Owner, "اختبار", office.Id);
        var trip = new Trip
        {
            Code = "R-LY-001", LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = fx.Clock.UtcNow.AddDays(2), ArrivalAtUtc = fx.Clock.UtcNow.AddDays(2).AddHours(3),
            BusNumber = "LY-BUS", SeatCapacity = 40, TicketPrice = paid, Status = TripStatus.Scheduled,
            OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var ticket = new Ticket
        {
            TicketNumber = "T-LY-0001", TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب النقاط",
            PassengerPhone = phone, Price = paid, PaidAmount = paid, Status = TicketStatus.Issued,
            OfficeId = office.Id, IssuedByUserId = owner.Id, IssuedAtUtc = fx.Clock.UtcNow, IsFree = free
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return new Fx(fx, db, actor, ticket, new LoyaltyService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "تذكرة مدفوعة: نقطة واحدة ورصيد ١ · والمجانية أو بلا هاتف: صفر")]
    public async Task Paid_Ticket_Earns_One_Point()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await f.Svc.EarnForTicketAsync(f.Ticket, f.Actor);
        Assert.Equal(1, await f.Svc.BalanceAsync("01000000999"));

        await f.Svc.EarnForTicketAsync(f.Ticket, f.Actor);   // لا تُحسب مرتين
        Assert.Equal(1, await f.Svc.BalanceAsync("01000000999"));

        var free = await SetupAsync(free: true);
        await using var _f2 = free.Db; await using var _d2 = free.Ctx;
        await free.Svc.EarnForTicketAsync(free.Ticket, free.Actor);
        Assert.Equal(0, await free.Svc.BalanceAsync("01000000999"));

        var noPhone = await SetupAsync(phone: "");
        await using var _f3 = noPhone.Db; await using var _d3 = noPhone.Ctx;
        await noPhone.Svc.EarnForTicketAsync(noPhone.Ticket, noPhone.Actor);
        Assert.Equal(0, await noPhone.Svc.BalanceAsync(""));
    }

    [Fact(DisplayName = "الإلغاء يعكس النقاط مرة واحدة فقط")]
    public async Task Cancel_Reverses_Once()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await f.Svc.EarnForTicketAsync(f.Ticket, f.Actor);
        await f.Svc.ReverseForTicketAsync(f.Ticket, f.Actor);
        Assert.Equal(0, await f.Svc.BalanceAsync("01000000999"));
        await f.Svc.ReverseForTicketAsync(f.Ticket, f.Actor);
        Assert.Equal(0, await f.Svc.BalanceAsync("01000000999"));
        Assert.Equal(2, await f.Ctx.LoyaltyPoints.CountAsync());
    }

    [Fact(DisplayName = "١٠ نقاط ⇒ كوبون خصم ٥٪ لمرة واحدة، والرصيد يصبح صفرًا، وأقل من ١٠ يُرفض")]
    public async Task Redeem_Ten_Points_For_Five_Percent_Coupon()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var early = await f.Svc.RedeemAsync("01000000999", f.Actor);
        Assert.False(early.Succeeded);
        Assert.Equal("insufficient_points", early.Code);

        for (var i = 0; i < 10; i++)
        {
            f.Ctx.LoyaltyPoints.Add(new LoyaltyPoint { Phone = "01000000999", Points = 1, Kind = "earn", AtUtc = f.Db.Clock.UtcNow, UserId = f.Actor.UserId });
        }
        await f.Ctx.SaveChangesAsync();
        Assert.Equal(10, await f.Svc.BalanceAsync("01000000999"));

        var r = await f.Svc.RedeemAsync("01000000999", f.Actor);
        Assert.True(r.Succeeded, r.Error);
        var coupon = await f.Ctx.Coupons.AsNoTracking().SingleAsync(c => c.Code == r.Value);
        Assert.Equal("percent", coupon.Kind);
        Assert.Equal(5m, coupon.Value);
        Assert.Equal(1, coupon.MaxUses);
        Assert.Equal(0, await f.Svc.BalanceAsync("01000000999"));
    }
}
