using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٧ ديسمبر: **الإبطال بدل الحذف** لحافلة/صيانة/تعبئة.
/// السجل لا يُحذف أبدًا: يُوسم ملغى بسبب ووقت وفاعل، يبقى في الشاشة مشطوبًا،
/// ويخرج من المجاميع والتقارير والتنبيهات. والإرجاع يمحو الوسم بسطر سجل.
/// </summary>
public class FleetVoidTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor owner, Office office, Bus bus, FleetService fleet, AuditService audit)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "VD", Name = "مكتب الإبطال", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerVD", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerVD", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "VD-900", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        return (fx, db, actor, office, bus, fleet, audit);
    }

    [Fact(DisplayName = "الإبطال بدل الحذف: تعبئة الوقود تبقى في القاعدة وتخرج من السارية")]
    public async Task Fuel_void_keeps_row_and_marks_it()
    {
        var (fx, db, actor, office, bus, fleet, audit) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var saved = await fleet.SaveFuelAsync(actor, 0, new FuelRequest
        {
            BusId = bus.Id, Date = "2026-12-26", Litres = 120, Cost = 1800, OdometerKm = 5000
        });
        Assert.True(saved.Succeeded);
        var id = saved.Value!.Id;

        var v = await fleet.SetFuelVoidAsync(actor, id, true, "تعبئة مكرّرة بالخطأ");
        Assert.True(v.Succeeded);

        // السجل لم يُحذف.
        var row = await db.FuelLogs.AsNoTracking().SingleAsync(f => f.Id == id);
        Assert.True(row.IsVoided);
        Assert.Equal("تعبئة مكرّرة بالخطأ", row.VoidReason);
        Assert.Equal(actor.UserId, row.VoidedByUserId);
        Assert.NotNull(row.VoidedAtUtc);

        // سطر السجل يحمل السبب.
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "FuelLog" && a.EntityId == id.ToString())
            .OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("إبطال تعبئة وقود", log.Action);
        Assert.Contains("تعبئة مكرّرة بالخطأ", log.Details);
    }

    [Fact(DisplayName = "الإبطال بدل الحذف: بلا سبب يُرفض، والتكرار يُرفض، والإرجاع يمحو الوسم")]
    public async Task Void_rules_reason_required_no_double_void_and_restore()
    {
        var (fx, db, actor, office, bus, fleet, audit) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var m = await fleet.SaveMaintenanceAsync(actor, 0, new MaintenanceRequest
        {
            BusId = bus.Id, Date = "2026-12-26", Type = "تغيير زيت", Cost = 950, OdometerKm = 5000
        });
        Assert.True(m.Succeeded);
        var id = m.Value!.Id;

        var noReason = await fleet.SetMaintenanceVoidAsync(actor, id, true, "   ");
        Assert.False(noReason.Succeeded);
        Assert.Equal("reason_required", noReason.Code);

        Assert.True((await fleet.SetMaintenanceVoidAsync(actor, id, true, "سجل بالخطأ")).Succeeded);
        var again = await fleet.SetMaintenanceVoidAsync(actor, id, true, "مرة أخرى");
        Assert.False(again.Succeeded);
        Assert.Equal("already_voided", again.Code);

        Assert.True((await fleet.SetMaintenanceVoidAsync(actor, id, false, null)).Succeeded);
        var row = await db.BusMaintenances.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.False(row.IsVoided);
        Assert.Null(row.VoidReason);
        Assert.Null(row.VoidedByUserId);

        var actions = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "BusMaintenance" && a.EntityId == id.ToString())
            .Select(a => a.Action).ToListAsync();
        Assert.Contains("إبطال صيانة", actions);
        Assert.Contains("إرجاع صيانة", actions);
    }

    [Fact(DisplayName = "الإبطال بدل الحذف: من لا يملك إدارة الأسطول لا يُبطل سجلًا")]
    public async Task Void_requires_fleet_permission()
    {
        var (fx, db, actor, office, bus, fleet, audit) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var other = new Office { Code = "VX", Name = "مكتب آخر", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(other);
        await db.SaveChangesAsync();
        // موظف حجز في مكتب آخر: بلا صلاحية إدارة أسطول (المدير والمالك يرون كل المكاتب بحكم أدوارهما).
        var intruder = new Actor(actor.UserId + 99, "clerkVX", Role.BookingClerk, "اختبار", other.Id);

        var f = await fleet.SaveFuelAsync(actor, 0, new FuelRequest { BusId = bus.Id, Date = "2026-12-26", Litres = 50, Cost = 750 });
        Assert.True(f.Succeeded);

        var denied = await fleet.SetFuelVoidAsync(intruder, f.Value!.Id, true, "محاولة");
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);
        Assert.False((await db.FuelLogs.AsNoTracking().SingleAsync(x => x.Id == f.Value!.Id)).IsVoided);
    }

    [Fact(DisplayName = "الإبطال بدل الحذف: التعبئة الملغاة لا تدخل حساب لتر/١٠٠كم")]
    public async Task Voided_fuel_is_excluded_from_efficiency()
    {
        var logs = new[]
        {
            new FuelLog { Id = 1, BusId = 5, Date = new DateTime(2026, 12, 1), Litres = 200, OdometerKm = 10000 },
            new FuelLog { Id = 2, BusId = 5, Date = new DateTime(2026, 12, 10), Litres = 200, OdometerKm = 10500 },
            new FuelLog { Id = 3, BusId = 5, Date = new DateTime(2026, 12, 12), Litres = 900, OdometerKm = 10600,
                          VoidedAtUtc = new DateTime(2026, 12, 12, 1, 0, 0, DateTimeKind.Utc), VoidReason = "خطأ" }
        };
        var live = logs.Where(f => !f.IsVoided).ToList();
        var r = Assert.Single(FuelEfficiency.Compute(live, id => "حافلة " + id));
        Assert.Equal(500, r.Km);
        Assert.Equal(200m, r.Litres);   // التعبئة الملغاة (٩٠٠ لتر) مستبعدة
        Assert.Equal(40.0m, r.Per100);
        Assert.False(r.Alert);
    }
}
