using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البندين ٧–٨ (أمر المالك ٢٨ ديسمبر): سجل إطار بإطار بالموضع والتركيب والكيلومتر والنقشة،
/// تنبيه العمر بالكيلومتر وبعمق النقشة، تدوير بلا تصادم مواضع، وإزالة بالسبب لا بالحذف.
/// </summary>
public class TireTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Bus Bus, TireService Svc)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "TR1", Name = "مكتب الإطارات", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerTR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerTR", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "TR-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var svc = new TireService(db, fx.Clock, audit, new SettingsService(db));
        return (fx, db, actor, bus, svc);
    }

    [Fact(DisplayName = "الإطارات: تركيب، منع تصادم الموضع، تدوير، تنبيه العمر، وإزالة بالسبب")]
    public async Task Tires_Install_Rotate_Due_Remove()
    {
        var (fx, db, actor, bus, svc) = await Setup();
        await using var _fx = fx;
        await using var _db = db;

        var t1 = await svc.InstallAsync(actor, bus.Id, "T-100", "أمامي يمين", "ميشلان", "295/80", 1000, 8.5m);
        Assert.True(t1.Succeeded, t1.Error);
        // الموضع مشغول
        var dup = await svc.InstallAsync(actor, bus.Id, "T-200", "أمامي يمين", null, null, 1000, 7m);
        Assert.False(dup.Succeeded);
        Assert.Equal("position_busy", dup.Code);
        // موضع آخر
        var t2 = await svc.InstallAsync(actor, bus.Id, "T-200", "أمامي يسار", null, null, 1000, 7m);
        Assert.True(t2.Succeeded, t2.Error);

        // تدوير إلى موضع مشغول يُرفض، وإلى موضع فارغ يُقبل
        Assert.Equal("position_busy", (await svc.RotateAsync(actor, t1.Value!.Id, "أمامي يسار", null)).Code);
        Assert.True((await svc.RotateAsync(actor, t1.Value.Id, "خلفي يمين خارجي", 2000)).Succeeded);

        // العداد ٦٥٠٠٠ والتركيب ١٠٠٠ → ٦٤٠٠٠ كم على الإطار (الحد ٦٠٠٠٠) → يستحق التغيير
        var busRow = await db.Buses.FirstAsync(b => b.Id == bus.Id);
        busRow.OdometerKm = 65000;
        await db.SaveChangesAsync();
        var due = await svc.DueAsync(actor);
        Assert.Contains(due, d => d.SerialNumber == "T-100" && d.Reason.Contains("عمر الإطار"));

        // نقشة منخفضة تُدرج الإطار الآخر
        await svc.CheckTreadAsync(actor, t2.Value!.Id, 2.2m);
        var due2 = await svc.DueAsync(actor);
        Assert.Contains(due2, d => d.SerialNumber == "T-200" && d.Reason.Contains("النقشة"));

        // إزالة بلا سبب تُرفض، وبسبب تُقبل والسجل يبقى
        Assert.Equal("reason_required", (await svc.RemoveAsync(actor, t1.Value.Id, null, 65000)).Code);
        Assert.True((await svc.RemoveAsync(actor, t1.Value.Id, "نقشة منتهية", 65000)).Succeeded);
        var all = await svc.ListAsync(actor, null, true);
        Assert.Contains(all, t => t.SerialNumber == "T-100" && !t.IsActive && t.RemovedReason == "نقشة منتهية");

        // تقرير الاستهلاك يحسب متوسط عمر الإطار
        var cons = await svc.ConsumptionAsync(actor);
        Assert.Contains(cons, c => c.BusNumber == "TR-1" && c.Removed == 1);
    }
}
