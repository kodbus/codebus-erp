using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>ربط التتبع (تراب): اللوحة ومركز التكلفة ورقم التتبع — ما لا يُدخله المالك يبقى «غير مسجّل»، ولا يُفترض رقم.</summary>
public class TrackingLinkTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, FleetService Svc, Actor Owner, Office Office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "TR", Name = "مكتب التتبع", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "trk", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var svc = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        return (fx, db, svc, new Actor(user.Id, "trk", Role.Owner, "اختبار", office.Id), office);
    }

    [Fact(DisplayName = "حافلة جديدة بلا رقم تتبع تبقى «غير مسجّلة» ولا يُفترض لها رقم")]
    public async Task New_bus_has_no_tracking_id_by_default()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var created = await svc.CreateBusAsync(owner, new CreateBusRequest { Number = "5001", SeatCapacity = 50, BusType = "عادية", OfficeId = office.Id });
        Assert.True(created.Succeeded, created.Error);
        var bus = await db.Buses.FirstAsync(b => b.Number == "5001");
        Assert.Null(bus.TrackingProviderId);
        Assert.Null(bus.PlateNumber);
        Assert.Null(bus.CostCenter);
    }

    [Fact(DisplayName = "إدخال رقم التتبع يسجّل مزوّد التتبع وتاريخ الربط")]
    public async Task Setting_tracking_id_marks_provider_and_time()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var created = await svc.CreateBusAsync(owner, new CreateBusRequest { Number = "5002", SeatCapacity = 50, BusType = "عادية", OfficeId = office.Id });
        Assert.True(created.Succeeded, created.Error);
        var id = created.Value!.Id;

        var updated = await svc.UpdateBusAsync(owner, id, "5002", 50, "عادية", plateNumber: "1234 أ ب", costCenter: "CC-5002", trackingProviderId: "TRB-9001", trackingProvider: "جهاز تتبع");
        Assert.True(updated.Succeeded, updated.Error);
        var bus = await db.Buses.FirstAsync(b => b.Id == id);
        Assert.Equal("TRB-9001", bus.TrackingProviderId);
        Assert.Equal("جهاز تتبع", bus.TrackingProvider);
        Assert.Equal("1234 أ ب", bus.PlateNumber);
        Assert.Equal("CC-5002", bus.CostCenter);
        Assert.NotNull(bus.TrackingLinkedAtUtc);
    }

    [Fact(DisplayName = "تعديل بلا بيانات تتبع لا يمسح ما سُجّل")]
    public async Task Update_without_tracking_fields_keeps_them()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var created = await svc.CreateBusAsync(owner, new CreateBusRequest { Number = "5003", SeatCapacity = 50, BusType = "عادية", OfficeId = office.Id });
        var id = created.Value!.Id;
        await svc.UpdateBusAsync(owner, id, "5003", 50, "عادية", trackingProviderId: "TRB-1", plateNumber: "111", costCenter: "CC1");
        var again = await svc.UpdateBusAsync(owner, id, "5003", 50, "عادية");
        Assert.True(again.Succeeded, again.Error);
        var bus = await db.Buses.FirstAsync(b => b.Id == id);
        Assert.Equal("TRB-1", bus.TrackingProviderId);
        Assert.Equal("111", bus.PlateNumber);
        Assert.Equal("CC1", bus.CostCenter);
    }
}
