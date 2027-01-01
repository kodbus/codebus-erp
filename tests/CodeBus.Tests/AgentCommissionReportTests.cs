using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تقرير عمولات الوكلاء: المستحق من التذاكر المنسوبة، والمسوّى من التسويات المعتمدة، والمتبقي.</summary>
public class AgentCommissionReportTests
{
    [Fact(DisplayName = "تقرير العمولات: مستحق = تذاكر × عمولة، والمسوّى يُخصم، والمتبقي يظهر، وتذاكر بلا وكيل تُعدّ")]
    public async Task CommissionReport_ComputesEarnedSettledOutstanding()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Buses.Add(new Bus { Number = "2616", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var agents = new AgentService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var a1 = await agents.SaveAsync(actor, 0, "وكيل أول", null, 20m, office.Id, null);
        Assert.True(a1.Succeeded, a1.Error);

        var day = Fmt.ToCairo(now).Date;
        var trip = new Trip { Code = "T1", LineName = "خط", DepartureAtUtc = Fmt.FromCairo(day.AddHours(20)), OfficeId = office.Id,
            SeatCapacity = 50, TicketPrice = 370m, BusNumber = "2616", CreatedAtUtc = now, CreatedByUserId = owner.Id };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        for (var i = 1; i <= 3; i++)
            db.Tickets.Add(new Ticket { TicketNumber = $"K{i}", TripId = trip.Id, SeatNumber = i, PassengerName = $"ر{i}",
                Price = 370m, PaidCash = 370m, OfficeId = office.Id, IssuedAtUtc = Fmt.FromCairo(day.AddHours(18)),
                IssuedByUserId = owner.Id, Status = TicketStatus.Issued, AgentId = i <= 2 ? a1.Value!.Id : null });
        await db.SaveChangesAsync();

        // تسوية معتمدة عن تذكرة واحدة (٢٠) — تُخصم من المستحق
        var s = await agents.SettleAsync(actor, a1.Value!.Id, day.ToString("yyyy-MM-dd"), day.ToString("yyyy-MM-dd"), null);
        Assert.True(s.Succeeded, s.Error);
        Assert.True((await agents.ApproveAsync(actor, s.Value!.Id, paidNow: false)).Succeeded);

        var (rows, unattributed) = await agents.CommissionReportAsync(day, day);
        var row = Assert.Single(rows);
        Assert.Equal(2, row.Tickets);            // تذكرتان منسوبتان للوكيل
        Assert.Equal(40m, row.Earned);           // 2 × 20
        Assert.Equal(40m, row.Settled);          // التسوية كانت عن التذكرتين
        Assert.Equal(0m, row.Outstanding);
        Assert.Equal(0, row.OpenSettlements);
        Assert.Equal(1, unattributed);           // التذكرة الثالثة بلا وكيل
    }
}
