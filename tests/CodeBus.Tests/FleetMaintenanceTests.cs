using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تبويبا الصيانة والوقود في شاشة الأسطول: تُحفظ التكلفة والعداد، وسعر اللتر محسوب، والفصل بين المكاتب محفوظ.</summary>
public class FleetMaintenanceTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, FleetService fleet, Actor owner, Office o1, Office o2, Bus b1, Bus b2)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var o1 = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var b1 = await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = o1.Id });
        var b2 = await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "2616", SeatCapacity = 50, BusType = "عادية", OfficeId = o2.Id });
        Assert.True(b1.Succeeded, b1.Error);
        Assert.True(b2.Succeeded, b2.Error);
        return (fx, db, fleet, actor, o1, o2, b1.Value!, b2.Value!);
    }

    [Fact(DisplayName = "الأسطول/الصيانة: التكلفة والعداد يُحفظان، والتاريخ أو التكلفة الخطأ يُرفض، والمجموع يظهر للحافلة")]
    public async Task Maintenance_SavesAndRejects()
    {
        var (fx, db, fleet, actor, o1, _, b1, _) = await Setup();
        await using var _fx = fx;

        var bad = await fleet.SaveMaintenanceAsync(actor, 0, new MaintenanceRequest { BusId = b1.Id, Date = "31/02/2026", Cost = 500, Type = "زيت وفلاتر" });
        Assert.False(bad.Succeeded);
        Assert.Equal("invalid_date", bad.Code);

        var noCost = await fleet.SaveMaintenanceAsync(actor, 0, new MaintenanceRequest { BusId = b1.Id, Date = "2026-12-21", Cost = 0 });
        Assert.False(noCost.Succeeded);
        Assert.Equal("invalid_cost", noCost.Code);

        var ok = await fleet.SaveMaintenanceAsync(actor, 0, new MaintenanceRequest
        {
            BusId = b1.Id, Date = "2026-12-21", Type = "زيت وفلاتر", Cost = 1200m, OdometerKm = 145000,
            NextDate = "2027-03-21", NextKm = 155000, Note = "تغيير زيت"
        });
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(o1.Id, ok.Value!.OfficeId);

        var second = await fleet.SaveMaintenanceAsync(actor, 0, new MaintenanceRequest { BusId = b1.Id, Date = "2026-12-15", Type = "إطارات", Cost = 3000m });
        Assert.True(second.Succeeded, second.Error);

        var rows = await fleet.ListMaintenanceAsync(actor);
        Assert.Equal(2, rows.Count);
        Assert.Equal(4200m, rows.Sum(r => r.Cost));
        Assert.Equal("2026-12-21", rows[0].Date.ToString("yyyy-MM-dd"));

        // التعديل يغيّر التكلفة ولا ينشئ سجلًا جديدًا.
        var edit = await fleet.SaveMaintenanceAsync(actor, rows[0].Id, new MaintenanceRequest { BusId = b1.Id, Date = "2026-12-21", Type = "زيت وفلاتر", Cost = 1500m });
        Assert.True(edit.Succeeded, edit.Error);
        Assert.Equal(2, await db.BusMaintenances.CountAsync());
        Assert.Equal(1500m, (await db.BusMaintenances.AsNoTracking().FirstAsync(m => m.Id == rows[0].Id)).Cost);
    }

    [Fact(DisplayName = "الأسطول/الوقود: اللترات والتكلفة تُحفظان، وسعر اللتر = التكلفة ÷ اللترات، واللترات الصفرية تُرفض")]
    public async Task Fuel_SavesAndComputesPrice()
    {
        var (fx, db, fleet, actor, _, _, b1, _) = await Setup();
        await using var _fx = fx;

        var zero = await fleet.SaveFuelAsync(actor, 0, new FuelRequest { BusId = b1.Id, Date = "2026-12-21", Litres = 0, Cost = 750m });
        Assert.False(zero.Succeeded);
        Assert.Equal("invalid_litres", zero.Code);

        var ok = await fleet.SaveFuelAsync(actor, 0, new FuelRequest { BusId = b1.Id, Date = "2026-12-21", Litres = 50m, Cost = 750m, OdometerKm = 145300 });
        Assert.True(ok.Succeeded, ok.Error);

        var stored = await db.FuelLogs.AsNoTracking().FirstAsync(f => f.Id == ok.Value!.Id);
        Assert.Equal(50m, stored.Litres);
        Assert.Equal(750m, stored.Cost);
        Assert.Equal(15m, stored.PricePerLitre);

        var rows = await fleet.ListFuelAsync(actor);
        Assert.Single(rows);
        Assert.Equal(750m, rows.Sum(r => r.Cost));
    }

    [Fact(DisplayName = "الأسطول/الفصل: موظف مكتب لا يرى صيانة أو وقود مكتب آخر")]
    public async Task Maintenance_Fuel_AreOfficeScoped()
    {
        var (fx, db, fleet, owner, o1, o2, b1, b2) = await Setup();
        await using var _fx = fx;

        Assert.True((await fleet.SaveMaintenanceAsync(owner, 0, new MaintenanceRequest { BusId = b1.Id, Date = "2026-12-21", Cost = 100m })).Succeeded);
        Assert.True((await fleet.SaveMaintenanceAsync(owner, 0, new MaintenanceRequest { BusId = b2.Id, Date = "2026-12-21", Cost = 200m })).Succeeded);
        Assert.True((await fleet.SaveFuelAsync(owner, 0, new FuelRequest { BusId = b1.Id, Date = "2026-12-21", Litres = 10m, Cost = 150m })).Succeeded);
        Assert.True((await fleet.SaveFuelAsync(owner, 0, new FuelRequest { BusId = b2.Id, Date = "2026-12-21", Litres = 20m, Cost = 300m })).Succeeded);

        var clerk = new Actor(99, "clerk", Role.BookingClerk, "اختبار", o1.Id);
        var maint = await fleet.ListMaintenanceAsync(clerk);
        var fuel = await fleet.ListFuelAsync(clerk);
        Assert.Single(maint);
        Assert.Equal(100m, maint[0].Cost);
        Assert.Single(fuel);
        Assert.Equal(150m, fuel[0].Cost);

        // موظف لا يملك صلاحية إدارة الأسطول: لا يسجّل صيانة ولا وقودًا.
        var deniedMaint = await fleet.SaveMaintenanceAsync(clerk, 0, new MaintenanceRequest { BusId = b1.Id, Date = "2026-12-21", Cost = 100m });
        var deniedFuel = await fleet.SaveFuelAsync(clerk, 0, new FuelRequest { BusId = b1.Id, Date = "2026-12-21", Litres = 5m, Cost = 75m });
        Assert.False(deniedMaint.Succeeded);
        Assert.Equal("forbidden", deniedMaint.Code);
        Assert.False(deniedFuel.Succeeded);
        Assert.Equal("forbidden", deniedFuel.Code);
    }
}
