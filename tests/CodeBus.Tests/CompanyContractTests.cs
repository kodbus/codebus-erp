using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// عقود نقل الشركات (أمر المالك ٢٥ ديسمبر): سعر مقعد متفق لكل شركة، عقد الخط يتقدّم على عقد «كل الخطوط»،
/// وتحميل التذكرة على العقد مرة واحدة ولا على تذكرة مدفوعة.
/// </summary>
public class CompanyContractTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Clerk, Trip Trip, int TicketId,
        CompanyContractService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "CC", Name = "مكتب العقود", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "ccClerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "ccClerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "ccClerk", Role.Owner, "اختبار", office.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-CC1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق", Phone = "01000000700", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(mgr, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-26", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, audit);
        var sale = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "موظف شركة", PassengerPhone = "01000000701", PaidCash = 0m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        return new Fx(fx, db, office, actor, trip, sale.Value!.Id, new CompanyContractService(db, audit, fx.Clock));
    }

    [Fact(DisplayName = "إنشاء عقد: كود متسلسل، ورفض سعر صفر أو اسم قصير")]
    public async Task Create_Validates_And_Numbers()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var bad = await f.Svc.CreateAsync(f.Clerk, "شركة", null, null, null, null, 0m, 0m, null, null, null);
        Assert.False(bad.Succeeded);
        Assert.Equal("invalid_price", bad.Code);

        var first = await f.Svc.CreateAsync(f.Clerk, "شركة النور للنقل", "123-456", "أحمد", "01000000702",
            "طهطا ← رمسيس", 320m, 5000m, "2026-12-01", "2027-12-01", "عقد سنوي");
        Assert.True(first.Succeeded, first.Error);
        Assert.StartsWith("CC-2026-", first.Value!.Code);
        Assert.Equal(320m, first.Value.SeatPrice);

        var second = await f.Svc.CreateAsync(f.Clerk, "شركة ثانية", null, null, null, null, 350m, 0m, null, null, null);
        Assert.True(second.Succeeded, second.Error);
        Assert.NotEqual(first.Value.Code, second.Value.Code);
    }

    [Fact(DisplayName = "سعر العقد: عقد الخط يتقدّم على عقد كل الخطوط، والمعطّل لا يُحتسب")]
    public async Task Price_Prefers_Line_Contract()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var all = (await f.Svc.CreateAsync(f.Clerk, "شركة كل الخطوط", null, null, null, null, 380m, 0m, null, null, null)).Value!;
        var line = (await f.Svc.CreateAsync(f.Clerk, "شركة الخط", null, null, null, "طهطا ← رمسيس", 300m, 0m, null, null, null)).Value!;

        var price = await f.Svc.PriceForAsync("طهطا ← رمسيس");
        Assert.NotNull(price);
        Assert.Equal(line.Id, price!.Id);
        Assert.Equal(300m, price.SeatPrice);

        // خط آخر يرجع لعقد كل الخطوط
        var other = await f.Svc.PriceForAsync("سوهاج ← رمسيس");
        Assert.Equal(all.Id, other!.Id);

        // تعطيل الكل يترك الخط فقط
        Assert.True((await f.Svc.SetActiveAsync(f.Clerk, line.Id, false)).Succeeded);
        var afterDisable = await f.Svc.PriceForAsync("طهطا ← رمسيس");
        Assert.Equal(all.Id, afterDisable!.Id);
    }

    [Fact(DisplayName = "تحميل التذكرة على العقد: مرة واحدة، وبسعر العقد، ولا على تذكرة مدفوعة")]
    public async Task Charge_Rules()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var contract = (await f.Svc.CreateAsync(f.Clerk, "شركة النور", null, null, null, "طهطا ← رمسيس", 320m, 1000m, null, null, null)).Value!;

        var charge = await f.Svc.ChargeAsync(f.Clerk, contract.Id, f.TicketId, "تذكرة موظف");
        Assert.True(charge.Succeeded, charge.Error);
        Assert.Equal(320m, charge.Value!.Amount);

        var again = await f.Svc.ChargeAsync(f.Clerk, contract.Id, f.TicketId, null);
        Assert.False(again.Succeeded);
        Assert.Equal("already_charged", again.Code);

        var statement = await f.Svc.StatementAsync(contract.Id);
        Assert.Single(statement);
        Assert.Equal(320m, statement[0].Amount);
        Assert.Equal("طهطا ← رمسيس", statement[0].LineName);

        // تذكرة مدفوعة تُرفض
        var paidTicket = await f.Ctx.Tickets.FirstAsync(t => t.Id == f.TicketId);
        paidTicket.PaidAmount = 400m;
        await f.Ctx.SaveChangesAsync();
        var otherTicket = new Ticket
        {
            TicketNumber = "T-PAID-1", TripId = f.Trip.Id, SeatNumber = 6, PassengerName = "راكب دافع",
            Price = 400m, PaidAmount = 400m, Status = TicketStatus.Issued, IssuedAtUtc = f.Db.Clock.UtcNow,
            OfficeId = f.Office.Id, IssuedByUserId = f.Clerk.UserId
        };
        f.Ctx.Tickets.Add(otherTicket);
        await f.Ctx.SaveChangesAsync();
        var refused = await f.Svc.ChargeAsync(f.Clerk, contract.Id, otherTicket.Id, null);
        Assert.False(refused.Succeeded);
        Assert.Equal("already_paid", refused.Code);
    }
}
