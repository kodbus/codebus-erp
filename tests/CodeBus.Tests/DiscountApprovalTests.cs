using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>موافقات الخصم: طلب · اعتماد مدير · إصدار مرة واحدة · إبطال عند أي تغيير · لا يعتمد أحد طلبه.</summary>
public class DiscountApprovalTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-dapproval-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<(int tripId, Actor clerk, Actor manager)> SeedAsync(CodeBusDbContext db)
    {
        var office = new Office { Code = "A", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = DateTime.UtcNow, OfficeId = office.Id };
        var manager = new AppUser { UserName = "mgr", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = DateTime.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(clerk, manager); await db.SaveChangesAsync();
        var trip = new Trip { Code = "T-AP", LineName = "خط", DepartureAtUtc = new DateTime(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc), OfficeId = office.Id, SeatCapacity = 40, CreatedAtUtc = DateTime.UtcNow };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        return (trip.Id, new Actor(clerk.Id, "clerk", Role.BookingClerk, "test", office.Id), new Actor(manager.Id, "mgr", Role.Manager, "test", office.Id));
    }

    [Fact]
    public async Task Request_then_manager_approval_then_single_use()
    {
        using var db = Db();
        var clock = new Clock();
        var (tripId, clerk, manager) = await SeedAsync(db);
        var svc = new DiscountApprovalService(db, new AuditService(db, clock), clock);

        var req = await svc.RequestAsync(clerk, tripId, 5, "راكب", "0100", 500m, 150m, "ظرف عائلي");
        Assert.True(req.Ok, req.Message);

        // لا يعتمد أحد طلبه
        var self = await svc.DecideAsync(clerk, req.Id, true, null);
        Assert.False(self.Ok);

        var ok = await svc.DecideAsync(manager, req.Id, true, "موافق");
        Assert.True(ok.Ok);

        var consume = await svc.ConsumeAsync(req.Id, tripId, 5, 500m, 150m);
        Assert.True(consume.Ok);
        await svc.MarkUsedAsync(req.Id, 999);

        var again = await svc.ConsumeAsync(req.Id, tripId, 5, 500m, 150m);
        Assert.False(again.Ok);   // مرة واحدة فقط
    }

    [Fact]
    public async Task Any_change_invalidates_the_approval()
    {
        using var db = Db();
        var clock = new Clock();
        var (tripId, clerk, manager) = await SeedAsync(db);
        var svc = new DiscountApprovalService(db, new AuditService(db, clock), clock);
        var req = await svc.RequestAsync(clerk, tripId, 5, "راكب", null, 500m, 150m, "سبب واضح");
        await svc.DecideAsync(manager, req.Id, true, "ok");

        Assert.False((await svc.ConsumeAsync(req.Id, tripId, 6, 500m, 150m)).Ok);        // مقعد آخر
        Assert.False((await svc.ConsumeAsync(req.Id, tripId, 5, 600m, 150m)).Ok);        // سعر آخر
        Assert.False((await svc.ConsumeAsync(req.Id, tripId, 5, 500m, 200m)).Ok);        // خصم آخر
        Assert.True((await svc.ConsumeAsync(req.Id, tripId, 5, 500m, 150m)).Ok);         // الأصل يبقى صالحًا
    }

    [Fact]
    public async Task Approval_expires_after_thirty_minutes_and_rejection_needs_a_reason()
    {
        using var db = Db();
        var clock = new Clock();
        var (tripId, clerk, manager) = await SeedAsync(db);
        var svc = new DiscountApprovalService(db, new AuditService(db, clock), clock);

        var r1 = await svc.RequestAsync(clerk, tripId, 1, "أ", null, 400m, 100m, "سبب");
        await svc.DecideAsync(manager, r1.Id, true, null);
        clock.UtcNow = clock.UtcNow.AddMinutes(31);
        var expired = await svc.ConsumeAsync(r1.Id, tripId, 1, 400m, 100m);
        Assert.False(expired.Ok);
        Assert.Contains("انتهت", expired.Message);

        var r2 = await svc.RequestAsync(clerk, tripId, 2, "ب", null, 400m, 100m, "سبب");
        var noReason = await svc.DecideAsync(manager, r2.Id, false, null);
        Assert.False(noReason.Ok);
        var rejected = await svc.DecideAsync(manager, r2.Id, false, "الخصم عالٍ");
        Assert.True(rejected.Ok);
        var row = await db.DiscountApprovals.AsNoTracking().SingleAsync(x => x.Id == r2.Id);
        Assert.Equal("rejected", row.Status);
        Assert.Equal("الخصم عالٍ", row.DecisionNote);

        // السحب متاح لصاحب الطلب حتى لا يبقى معلّقًا
        var r3 = await svc.RequestAsync(clerk, tripId, 3, "ج", null, 400m, 100m, "سبب");
        Assert.True((await svc.WithdrawAsync(clerk, r3.Id)).Ok);
    }
}
