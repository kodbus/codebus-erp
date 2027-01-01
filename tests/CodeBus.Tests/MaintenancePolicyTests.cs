using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة هـ (أمر المالك ٢٨ ديسمبر): الحد الشهري لكل حافلة يُقاس بمصروف الشهر الفعلي،
/// وفوق مبلغ يحدده المالك لا يُغلق أمر الشغل إلا باعتماده هو.
/// </summary>
public class MaintenancePolicyTests
{
    [Fact(DisplayName = "هـ: الحد الشهري يميّز المتجاوز من الداخل، وبلا حد لا حكم")]
    public void Monthly_Limit_Evaluation()
    {
        var buses = new[] { (1, "١٠٠"), (2, "٢٠٠") };
        var costs = new[] { (BusId: 1, Cost: 1500m), (BusId: 2, Cost: 200m) };
        var rows = MaintenancePolicy.Evaluate(buses, 1000m, costs);
        var over = rows.First(r => r.BusId == 1);
        Assert.True(over.Over);
        Assert.Equal(150, over.Pct);
        Assert.False(rows.First(r => r.BusId == 2).Over);

        var noLimit = MaintenancePolicy.Evaluate(buses, 0m, costs);
        Assert.All(noLimit, r => Assert.False(r.Over));
        Assert.All(noLimit, r => Assert.False(r.HasLimit));
    }

    [Fact(DisplayName = "هـ: فوق حد الاعتماد لا يغلق المدير الأمر ويغلقه المالك")]
    public async Task Owner_Approval_Over_Threshold()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 6, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (owner, office, bus) = await SeedAsync(db, fx);
        await new SettingsService(db).SetAsync(MaintenancePolicy.OwnerApprovalKey, "1000", default);

        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t = (await svc.ReportFromFieldAsync(owner, bus.Id, "موتور", "تسريب زيت من الموتور", "سائق", null)).Value!;
        var tracked = await db.MaintenanceTickets.FirstAsync(x => x.Id == t.Id);
        tracked.LaborCost = 1500m;              // فوق الحد
        await db.SaveChangesAsync();

        var manager = new Actor(owner.UserId, "mgr", Role.Manager, "اختبار", office.Id);
        var denied = await svc.CloseAsync(manager, t.Id, "أُصلح في الورشة");
        Assert.False(denied.Succeeded);
        Assert.Equal("needs_owner_approval", denied.Code);

        var ok = await svc.CloseAsync(owner, t.Id, "أُصلح في الورشة واعتمده المالك");
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(MaintenanceTicketStatus.Closed, (await db.MaintenanceTickets.AsNoTracking().FirstAsync(x => x.Id == t.Id)).Status);
    }

    [Fact(DisplayName = "هـ: تحت حد الاعتماد يغلق المدير بلا انتظار")]
    public async Task Under_Threshold_Manager_Closes()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 6, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (owner, office, bus) = await SeedAsync(db, fx);
        await new SettingsService(db).SetAsync(MaintenancePolicy.OwnerApprovalKey, "1000", default);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t = (await svc.ReportFromFieldAsync(owner, bus.Id, "فرامل", "صوت في الفرامل الأمامية", "سائق", null)).Value!;
        var tracked = await db.MaintenanceTickets.FirstAsync(x => x.Id == t.Id);
        tracked.LaborCost = 400m;
        await db.SaveChangesAsync();
        var manager = new Actor(owner.UserId, "mgr", Role.Manager, "اختبار", office.Id);
        var r = await svc.CloseAsync(manager, t.Id, "غُيّرت الفحمات");
        Assert.True(r.Succeeded, r.Error);
    }

    private static async Task<(Actor actor, Office office, Bus bus)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "MP1", Name = "مكتب السياسة", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerMP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerMP", Role.Owner, "اختبار", office.Id);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "MP-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        return (actor, office, bus);
    }
}
