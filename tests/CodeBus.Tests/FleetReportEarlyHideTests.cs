using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة ب٤ (أمر المالك ٢٨ ديسمبر): بلاغ السائق من جواله مربوط بسائقه،
/// وشارة «تبليغ مبكر» عندما يصل البلاغ قبل الرحلة القادمة بـ١٢ ساعة أو أكثر،
/// والإخفاء بدل الحذف: البلاغ المخفي يخرج من القوائم ويبقى في الجدول، والمظهر يعيده،
/// ولا يخفيه إلا المالك، ولكل إخفاء سطر تدقيق.
/// </summary>
public class FleetReportEarlyHideTests
{
    [Fact(DisplayName = "ب٤: التبليغ المبكر = ١٢ ساعة قبل الرحلة القادمة أو أكثر")]
    public void Early_Report_Threshold()
    {
        var reported = new DateTime(2026, 12, 28, 6, 0, 0, DateTimeKind.Utc);
        Assert.True(MaintenanceTicketService.IsEarly(reported, reported.AddHours(12)));
        Assert.True(MaintenanceTicketService.IsEarly(reported, reported.AddHours(30)));
        Assert.False(MaintenanceTicketService.IsEarly(reported, reported.AddHours(11)));
        Assert.False(MaintenanceTicketService.IsEarly(reported, null));
        Assert.False(MaintenanceTicketService.IsEarly(reported, reported.AddHours(-3))); // رحلة مضت
    }

    [Fact(DisplayName = "ب٤: بلاغ السائق يُربط بسائقه ويظهر في القوائم")]
    public async Task Driver_Report_Is_Linked()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 6, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (actor, office, bus, driver) = await SeedAsync(db, fx);

        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await svc.ReportFromFieldAsync(actor, bus.Id, "فرامل", "صوت في الفرامل الأمامية", driver.FullName, "fault-x.jpg", driver.Id);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(driver.Id, r.Value!.ReportedByDriverId);

        var list = await svc.ListAsync(actor);
        Assert.Single(list);
        Assert.Equal(driver.Id, list[0].ReportedByDriverId);
    }

    [Fact(DisplayName = "ب٤: الإخفاء للمالك وحده، لا يحذف الصف، ويكتب سطر تدقيق؛ والإظهار يعيده")]
    public async Task Hide_Keeps_Row_And_Unhide_Restores()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 6, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var (owner, office, bus, driver) = await SeedAsync(db, fx);
        var svc = new MaintenanceTicketService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t = (await svc.ReportFromFieldAsync(owner, bus.Id, "فرامل", "صوت في الفرامل الأمامية", driver.FullName, null, driver.Id)).Value!;

        // غير المالك لا يخفيه
        var manager = new Actor(owner.UserId, "mgr", Role.Manager, "اختبار", office.Id);
        var denied = await svc.HideReportAsync(manager, t.Id);
        Assert.False(denied.Succeeded);

        var hid = await svc.HideReportAsync(owner, t.Id);
        Assert.True(hid.Succeeded, hid.Error);
        // الصف باقٍ في القاعدة
        var row = await db.MaintenanceTickets.AsNoTracking().FirstAsync(x => x.Id == t.Id);
        Assert.NotNull(row.HiddenAtUtc);
        Assert.Equal("ownerBH", row.HiddenBy);
        // خارج القوائم
        Assert.Empty(await svc.ListAsync(owner));
        // سطر تدقيق
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "إخفاء بلاغ عطل").ToListAsync();
        Assert.Single(log);
        Assert.Contains(t.Number, log[0].Details);

        var back = await svc.UnhideReportAsync(owner, t.Id);
        Assert.True(back.Succeeded, back.Error);
        Assert.Single(await svc.ListAsync(owner));
        var again = await db.MaintenanceTickets.AsNoTracking().FirstAsync(x => x.Id == t.Id);
        Assert.Null(again.HiddenAtUtc);
    }

    private static async Task<(Actor actor, Office office, Bus bus, Driver driver)> SeedAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "BH1", Name = "مكتب البلاغ", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerBH", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerBH", Role.Owner, "اختبار", office.Id);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "BH-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = new Driver { FullName = "سائق البلاغ", OfficeId = office.Id, IsActive = true };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        return (actor, office, bus, driver);
    }
}
