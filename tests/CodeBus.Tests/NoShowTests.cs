using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// «لم يحضر» (طلب المالك ٢٤ ديسمبر): لا يُسجَّل قبل انطلاق الرحلة، ويُطبَّق سياسة عدم الحضور
/// (لا يُرد / النصف / كامل)، ويُسجَّل سطر تدقيق بمن سجّله ووقته، ويُسقط المتبقي غير المدفوع.
/// </summary>
public class NoShowTests
{
    private sealed record Ctx(TestDb Fx, CodeBusDbContext Db, Office Office, Actor Actor, Trip Trip);

    private static async Task<Ctx> SetupAsync(string noShowPolicy)
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "NS", Name = "مكتب عدم الحضور", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerNS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerNS", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-NS1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000555", OfficeId = office.Id })).Value!;
        var future = fx.Clock.UtcNow.AddHours(6);
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = Fmt.ToCairo(future).ToString("yyyy-MM-dd"), Time = Fmt.ToCairo(future).ToString("HH:mm"),
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        await new RefundPolicyService(new SettingsService(db), db).SaveAsync(new List<RefundPolicyService.Tier>(), noShowPolicy, true);
        return new Ctx(fx, db, office, actor, trip);
    }

    /// <summary>يُقدّم موعد انطلاق الرحلة أو يؤخّره كما لو أن الحافلة انطلقت/لم تنطلق بعد.</summary>
    private static async Task DepartAsync(Ctx ctx, double hoursFromNow)
    {
        await ctx.Db.Database.ExecuteSqlRawAsync("UPDATE Trips SET DepartureAtUtc = {0} WHERE Id = {1}",
            ctx.Fx.Clock.UtcNow.AddHours(hoursFromNow).ToString("yyyy-MM-dd HH:mm:ss"), ctx.Trip.Id);
        ctx.Db.Entry(ctx.Trip).State = EntityState.Detached;
    }

    private static async Task<Ticket> SellAsync(Ctx ctx, decimal paid, decimal price = 400m)
    {
        var booking = new BookingService(ctx.Db, ctx.Fx.Clock, new AuditService(ctx.Db, ctx.Fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = ctx.Trip.Id, Count = 1, SeatNumber = 5, PassengerName = "راكب لم يحضر",
            PassengerPhone = "01000000444", PaidCash = paid, Price = price
        }, ctx.Actor);
        Assert.True(sale.Succeeded, sale.Error);
        return await ctx.Db.Tickets.AsNoTracking().FirstAsync(t => t.Id == sale.Value!.First().Id);
    }

    [Fact(DisplayName = "لا يُسجَّل عدم الحضور قبل انطلاق الرحلة")]
    public async Task Rejects_Before_Departure()
    {
        var ctx = await SetupAsync("forfeit");
        await using var _f = ctx.Fx; await using var _d = ctx.Db;
        var ticket = await SellAsync(ctx, 400m);
        await DepartAsync(ctx, 3);
        var booking = new BookingService(ctx.Db, ctx.Fx.Clock, new AuditService(ctx.Db, ctx.Fx.Clock));
        var result = await booking.MarkNoShowAsync(ticket.Id, ctx.Actor);
        Assert.False(result.Succeeded);
        Assert.Equal("not_departed", result.Code);
        var still = await ctx.Db.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
        Assert.Equal(TicketStatus.Issued, still.Status);
    }

    [Fact(DisplayName = "بعد الانطلاق وسياسة «لا يُرد شيء»: تُسجَّل الحالة بلا أي حركة خزينة + سطر تدقيق")]
    public async Task Forfeit_Records_Status_And_Audit()
    {
        var ctx = await SetupAsync("forfeit");
        await using var _f = ctx.Fx; await using var _d = ctx.Db;
        var ticket = await SellAsync(ctx, 400m);
        await DepartAsync(ctx, -2);
        var booking = new BookingService(ctx.Db, ctx.Fx.Clock, new AuditService(ctx.Db, ctx.Fx.Clock));
        var result = await booking.MarkNoShowAsync(ticket.Id, ctx.Actor);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(0m, result.Value!.Refunded);

        var after = await ctx.Db.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
        Assert.Equal(TicketStatus.NoShow, after.Status);
        Assert.Empty(await ctx.Db.TreasuryTransactions.AsNoTracking().Where(m => m.Category == "عدم حضور").ToListAsync());
        var audit = await ctx.Db.AuditLogs.AsNoTracking().Where(a => a.Action == "لم يحضر" && a.EntityId == ticket.Id.ToString()).ToListAsync();
        Assert.Single(audit);
        Assert.Equal(ctx.Actor.UserName, audit[0].UserName);
        Assert.Contains("لا يُرد شيء", audit[0].Details);
    }

    [Fact(DisplayName = "سياسة «النصف»: يُرد نصف المدفوع على مكتب التحصيل")]
    public async Task Half_Refunds_Half()
    {
        var ctx = await SetupAsync("half");
        await using var _f = ctx.Fx; await using var _d = ctx.Db;
        var ticket = await SellAsync(ctx, 400m);
        await DepartAsync(ctx, -2);
        var booking = new BookingService(ctx.Db, ctx.Fx.Clock, new AuditService(ctx.Db, ctx.Fx.Clock));
        var result = await booking.MarkNoShowAsync(ticket.Id, ctx.Actor);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(200m, result.Value!.Refunded);
        var refund = await ctx.Db.TreasuryTransactions.AsNoTracking().SingleAsync(m => m.Category == "عدم حضور");
        Assert.Equal(200m, refund.Amount);
        Assert.Equal(ctx.Office.Id, refund.OfficeId);
    }

    [Fact(DisplayName = "المتبقي غير المدفوع يُسقَط: لا يبقى دين على راكب لم يستقلّ")]
    public async Task Unpaid_Balance_Is_Written_Off()
    {
        var ctx = await SetupAsync("forfeit");
        await using var _f = ctx.Fx; await using var _d = ctx.Db;
        var ticket = await SellAsync(ctx, 300m);
        await DepartAsync(ctx, -2);
        var booking = new BookingService(ctx.Db, ctx.Fx.Clock, new AuditService(ctx.Db, ctx.Fx.Clock));
        var result = await booking.MarkNoShowAsync(ticket.Id, ctx.Actor);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(100m, result.Value!.WrittenOff);
        var writeOff = await ctx.Db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == "ticketwriteoff" && e.SourceId == ticket.Id.ToString()).ToListAsync();
        Assert.Single(writeOff);
    }
}
