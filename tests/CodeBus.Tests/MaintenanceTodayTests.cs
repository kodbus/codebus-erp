using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة ج (أمر المالك ٢٨ ديسمبر): «صيانة اليوم» تعمل بضغطة —
/// أمر شغل يُفتح من التنبيه نفسه، و«تم الإصلاح» من جوال الميكانيكي يسجّل الملاحظة والصورة
/// ويحوّل التذكرة إلى «قيد العمل» بلا إغلاق وبلا حذف، والإغلاق يبقى بضوابطه للمسؤول.
/// </summary>
public class MaintenanceTodayTests
{
    [Fact(DisplayName = "ج: فتح أمر شغل من التنبيه يحمل الصنف وسبب التنبيه بلا إعادة كتابة")]
    public async Task Open_From_Alert_Carries_Reason()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 5, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));

        var r = await svc.OpenFromAlertAsync(actor, bus.Id, "زيت", "تجاوز ٥٠٠٠ كم منذ آخر تغيير زيت");
        Assert.True(r.Succeeded, r.Error);
        var t = r.Value!;
        Assert.Equal("زيت", t.FaultType);
        Assert.Contains("تجاوز ٥٠٠٠ كم", t.Description);
        Assert.Equal(MaintenanceTicketStatus.Open, t.Status);
        Assert.Single(await svc.ListAsync(actor));
    }

    [Fact(DisplayName = "ج: من لا يملك صلاحية الصيانة لا يفتح أمر شغل من التنبيه")]
    public async Task Open_From_Alert_Needs_Maintenance_Capability()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 5, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (_, office, bus) = await SeedAsync(db, fx);
        var clerk = new Actor(999, "clerk", Role.BookingClerk, "اختبار", office.Id);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await svc.OpenFromAlertAsync(clerk, bus.Id, "زيت", "سبب");
        Assert.False(r.Succeeded);
        Assert.Empty(await db.MaintenanceTickets.AsNoTracking().ToListAsync());
    }

    [Fact(DisplayName = "ج: «تم الإصلاح» من الميدان يسجّل الملاحظة والصورة ولا يغلق التذكرة")]
    public async Task Repair_Done_Records_And_Keeps_Ticket_Open_For_Review()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 5, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus) = await SeedAsync(db, fx);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t = (await svc.ReportFromFieldAsync(actor, bus.Id, "فرامل", "صوت في الفرامل", "سائق", null)).Value!;

        var r = await svc.MarkRepairedAsync(actor, t.Id, "غُيّرت الفحمات", "repair-1.jpg");
        Assert.True(r.Succeeded, r.Error);
        var row = await db.MaintenanceTickets.AsNoTracking().FirstAsync(x => x.Id == t.Id);
        Assert.Equal(MaintenanceTicketStatus.InProgress, row.Status);   // قيد المراجعة، لا مغلقة
        Assert.Null(row.ClosedAtUtc);
        Assert.NotNull(row.RepairedAtUtc);
        Assert.Equal("ownerJT", row.RepairedByName);
        Assert.Equal("غُيّرت الفحمات", row.RepairNote);
        Assert.Equal("repair-1.jpg", row.RepairMediaPath);

        // سطر تدقيق للإصلاح
        Assert.Single(await db.AuditLogs.AsNoTracking().Where(a => a.Action == "تم الإصلاح من الميدان").ToListAsync());

        // تذكرة مغلقة لا تُعلَن مصلَّحة مرة أخرى
        var tracked = await db.MaintenanceTickets.FirstAsync(x => x.Id == t.Id);
        tracked.Status = MaintenanceTicketStatus.Closed;
        tracked.ClosedAtUtc = fx.Clock.UtcNow;
        await db.SaveChangesAsync();
        var again = await svc.MarkRepairedAsync(actor, t.Id, "محاولة ثانية", null);
        Assert.False(again.Succeeded);
    }

    private static async Task<(Actor actor, Office office, Bus bus)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "JT1", Name = "مكتب اليوم", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerJT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerJT", Role.Owner, "اختبار", office.Id);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "JT-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        return (actor, office, bus);
    }
}
