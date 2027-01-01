using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class AgentLimitTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-agentlim-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static Actor Owner => new(1, "owner", Role.Owner);

    private static async Task<(int agentId, int tripId, int officeId, int userId)> SeedAsync(CodeBusDbContext db, decimal perTicket)
    {
        var office = new Office { Code = "A", Name = "مكتب اختبار", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var user = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(user); await db.SaveChangesAsync();
        var trip = new Trip { Code = "T1", LineName = "خط", DepartureAtUtc = new DateTime(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc), OfficeId = office.Id, SeatCapacity = 50, CreatedAtUtc = DateTime.UtcNow };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var svc = new AgentService(db, new Clock(), new AuditService(db, new Clock()));
        var r = await svc.SaveAsync(Owner, 0, "وكيل أ", "0100", perTicket, office.Id, null, null);
        Assert.True(r.Succeeded);
        return (r.Value!.Id, trip.Id, office.Id, user.Id);
    }

    [Fact]
    public async Task No_limit_means_no_over_limit_flag()
    {
        using var db = Db();
        var (agentId, tripId, officeId, userId) = await SeedAsync(db, 10m);
        for (var i = 1; i <= 3; i++)
            db.Tickets.Add(new Ticket { TicketNumber = $"T{i}", TripId = tripId, SeatNumber = i, PassengerName = "راكب", Price = 100m, PaidAmount = 100m, OfficeId = officeId, IssuedByUserId = userId, IssuedAtUtc = DateTime.UtcNow, Status = TicketStatus.Issued, AgentId = agentId });
        await db.SaveChangesAsync();

        var svc = new AgentService(db, new Clock(), new AuditService(db, new Clock()));
        var row = (await svc.ListAsync()).Single();
        Assert.Equal(30m, row.Unsettled);
        Assert.Null(row.CreditLimit);
        Assert.False(row.OverLimit);
    }

    [Fact]
    public async Task Over_limit_is_a_flag_and_approved_settlement_reduces_unsettled()
    {
        using var db = Db();
        var (agentId, tripId, officeId, userId) = await SeedAsync(db, 10m);
        for (var i = 1; i <= 3; i++)
            db.Tickets.Add(new Ticket { TicketNumber = $"T{i}", TripId = tripId, SeatNumber = i, PassengerName = "راكب", Price = 100m, PaidAmount = 100m, OfficeId = officeId, IssuedByUserId = userId, IssuedAtUtc = DateTime.UtcNow, Status = TicketStatus.Issued, AgentId = agentId });
        await db.SaveChangesAsync();

        var svc = new AgentService(db, new Clock(), new AuditService(db, new Clock()));
        await svc.SaveAsync(Owner, agentId, "وكيل أ", "0100", 10m, officeId, null, 20m);
        var row = (await svc.ListAsync()).Single();
        Assert.Equal(20m, row.CreditLimit);
        Assert.True(row.OverLimit);   // 30 > 20 — تنبيه فقط

        // تسوية معتمدة بـ20 تُنزل المستحق إلى 10 فلا تجاوز.
        db.AgentSettlements.Add(new AgentSettlement { AgentId = agentId, AgentName = "وكيل أ", FromDate = "2026-12-01", ToDate = "2026-12-31", TicketsCount = 2, CommissionPerTicket = 10m, TotalCommission = 20m, Status = "معتمد", CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var after = (await svc.ListAsync()).Single();
        Assert.Equal(10m, after.Unsettled);
        Assert.False(after.OverLimit);
    }

    [Fact]
    public async Task Zero_or_negative_limit_is_stored_as_no_limit()
    {
        using var db = Db();
        var (agentId, _, officeId, _) = await SeedAsync(db, 5m);
        var svc = new AgentService(db, new Clock(), new AuditService(db, new Clock()));
        await svc.SaveAsync(Owner, agentId, "وكيل أ", "0100", 5m, officeId, null, 0m);
        var row = (await svc.ListAsync()).Single();
        Assert.Null(row.CreditLimit);
    }
}
