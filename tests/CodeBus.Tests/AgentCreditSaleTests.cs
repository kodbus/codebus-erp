using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٣٠ ديسمبر — البند ٢٠: حدّ ائتمان الوكيل عند البيع.
/// رصيد المحفظة بعد خصم صافي التذكرة لا ينزل تحت الحدّ. المنع قبل أي كتابة، والتجاوز للمالك وحده ومسجّل.
/// </summary>
public class AgentCreditSaleTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, BookingService booking, AgentService agents, Actor owner, Actor clerk, int tripId)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "CR", Name = "مكتب ائتمان", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owncr", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        var clerk = new AppUser { UserName = "clkcr", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = now, OfficeId = office.Id };
        db.Users.AddRange(owner, clerk); await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-CR", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", BusNumber = "9",
            SeatCapacity = 40, TicketPrice = 200m, Status = TripStatus.Scheduled, OfficeId = office.Id,
            DepartureAtUtc = now.AddHours(3), ArrivalAtUtc = now.AddHours(6), CreatedAtUtc = now, CreatedByUserId = owner.Id
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new BookingService(db, fx.Clock, audit), new AgentService(db, fx.Clock, audit),
            new Actor(owner.Id, "owncr", Role.Owner, "اختبار"),
            new Actor(clerk.Id, "clkcr", Role.BookingClerk, "اختبار", office.Id), trip.Id);
    }

    [Fact(DisplayName = "البند ٢٠: رصيد الوكيل تحت الحدّ يمنع البيع برسالة تحمل الحد والرصيد والمطلوب والفرق، بلا تذكرة ولا خزينة")]
    public async Task Credit_Limit_Blocks_Sale_With_Numbers()
    {
        var (fx, db, booking, agents, owner, clerk, tripId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var a = await agents.SaveAsync(owner, 0, "وكيل محدود", "01000000000", 0m, null, null, 100m);
        Assert.True(a.Succeeded, a.Error);
        var agentId = a.Value!.Id;

        var ticketsBefore = await db.Tickets.CountAsync();
        var treasuryBefore = await db.TreasuryTransactions.CountAsync();

        var req = new BookSeatRequest
        {
            TripId = tripId, SeatNumber = 7, PassengerName = "راكب ائتمان", PassengerPhone = "01000000001",
            PaidCash = 200m, AgentId = agentId
        };
        var r = await booking.BookSeatAsync(req, clerk);
        Assert.False(r.Succeeded);
        Assert.Equal("agent_credit_limit", r.Code);
        foreach (var part in new[] { "الحد", "الرصيد الحالي", "المبلغ المطلوب", "الفرق" })
            Assert.Contains(part, r.Error);

        Assert.Equal(ticketsBefore, await db.Tickets.CountAsync());            // لا تذكرة
        Assert.Equal(treasuryBefore, await db.TreasuryTransactions.CountAsync()); // لا حركة خزينة
    }

    [Fact(DisplayName = "البند ٢٠: المالك يتجاوز بزر صريح فيُسجَّل في التدقيق، والموظف لا يستطيع التجاوز")]
    public async Task Owner_Override_Works_And_Is_Audited()
    {
        var (fx, db, booking, agents, owner, clerk, tripId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var a = await agents.SaveAsync(owner, 0, "وكيل محدود ٢", "01000000000", 0m, null, null, 100m);
        var agentId = a.Value!.Id;

        var clerkTry = new BookSeatRequest
        {
            TripId = tripId, SeatNumber = 8, PassengerName = "راكب موظف", PassengerPhone = "01000000002",
            PaidCash = 200m, AgentId = agentId, AllowOverCredit = true
        };
        var rc = await booking.BookSeatAsync(clerkTry, clerk);
        Assert.False(rc.Succeeded);                       // الموظف لا يتجاوز ولو أرسل العلم

        var ownerTry = new BookSeatRequest
        {
            TripId = tripId, SeatNumber = 9, PassengerName = "راكب مالك", PassengerPhone = "01000000003",
            PaidCash = 200m, AgentId = agentId, AllowOverCredit = true
        };
        var ro = await booking.BookSeatAsync(ownerTry, owner);
        Assert.True(ro.Succeeded, ro.Error);
        Assert.Contains(await db.AuditLogs.Select(x => x.Action).ToListAsync(),
            x => x.Contains("تجاوز حدّ ائتمان"));
    }
}
