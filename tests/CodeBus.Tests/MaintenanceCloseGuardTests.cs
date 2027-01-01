using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ٦ من منظومة الصيانة (أمر المالك ٢٨ ديسمبر): لا يُغلق أمر الشغل بلا تكلفة فعلية
/// وقطعة مسجَّلة، أو بسبب مكتوب — ولا يُحذف شيء، الإغلاق حالة موثّقة.
/// </summary>
public class MaintenanceCloseGuardTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Core", "Services");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "أمر الشغل: يُغلق بتكلفة وقطعة، أو بسبب مكتوب — وإلا يُرفض")]
    public async Task Close_Requires_Cost_Or_Written_Reason()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "MT1", Name = "مكتب الصيانة", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerMT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerMT", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "MT-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var svc = new MaintenanceTicketService(db, fx.Clock, audit);

        // ١) أمر بلا تكلفة وبلا سبب → يُرفض
        var t1 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "محرك", Workshop = "ورشة النور" })).Value!;
        var denied = await svc.CloseAsync(actor, t1.Id, null);
        Assert.False(denied.Succeeded);
        Assert.Equal("close_needs_cost_or_reason", denied.Code);

        // ٢) نفس الأمر بكتلفة أجرة فقط وبلا قطعة وبلا سبب → يُرفض (تكلفة بلا قطعة ولا بيان)
        var t2 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "فرامل", LaborCost = 300m, Workshop = "ورشة النور" })).Value!;
        var denied2 = await svc.CloseAsync(actor, t2.Id, null);
        Assert.False(denied2.Succeeded);
        Assert.Equal("close_needs_parts_or_reason", denied2.Code);

        // ٣) بسبب مكتوب → يُقبل
        var ok1 = await svc.CloseAsync(actor, t2.Id, "فُحصت الفرامل وضُبطت، لا قطع مطلوبة");
        Assert.True(ok1.Succeeded, ok1.Error);

        // ٤) بقطعة مصروفة من المخزن → يُقبل
        var part = new Part { Name = "فلتر زيت", Quantity = 10, UnitPrice = 120m, MinQuantity = 2 };
        db.Parts.Add(part);
        await db.SaveChangesAsync();
        var t3 = (await svc.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "زيت وفلاتر", Workshop = "ورشة النور" })).Value!;
        var added = await svc.AddPartAsync(actor, t3.Id, part.Id, 1);
        Assert.True(added.Succeeded, added.Error);
        var ok2 = await svc.CloseAsync(actor, t3.Id, null);
        Assert.True(ok2.Succeeded, ok2.Error);
        // القطعة خُصمت من المخزن فعلًا
        Assert.Equal(9, (await db.Parts.FirstAsync(p => p.Id == part.Id)).Quantity);
        // والورشة محفوظة على الأمر
        Assert.Equal("ورشة النور", (await db.MaintenanceTickets.FirstAsync(t => t.Id == t3.Id)).Workshop);
    }

    [Fact(DisplayName = "الورشة حقل في أمر الشغل، والقاعدة مكتوبة في الخدمة")]
    public void Workshop_Field_And_Guard_Exist()
    {
        var svc = Read("MaintenanceTicketService.cs");
        Assert.Contains("close_needs_cost_or_reason", svc);
        Assert.Contains("close_needs_parts_or_reason", svc);
        Assert.Contains("public string? Workshop { get; set; }", svc);
    }
}
