using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٥ (شريحة أولى) — تتبع الصنف: صلاحية تلزمها تاريخ، دفعة تلزمها رقم، وبلا تتبع لا يلزم شيء.
/// </summary>
public class PartTrackingTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, PartService Svc)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 17, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PT", Name = "مكتب التتبع", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPT", Role.Owner, "اختبار", office.Id);
        return (fx, db, actor, new PartService(db, fx.Clock, new AuditService(db, fx.Clock)));
    }

    [Fact(DisplayName = "تتبع الصنف: صلاحية بلا تاريخ مرفوضة، ودفعة بلا رقم مرفوضة، والمكتمل يُحفظ")]
    public async Task Tracking_Rules()
    {
        var (fx, db, actor, svc) = await Setup();
        await using var _fx = fx; await using var _db = db;

        var plain = await svc.AddAsync(actor, "زيت محرك", "OIL-1", 5, 300m, 1, actor.OfficeId);
        Assert.True(plain.Succeeded, plain.Error);
        Assert.Equal("none", plain.Value!.TrackingType);

        var noDate = await svc.AddAsync(actor, "شحم", "GRS-1", 3, 100m, 0, actor.OfficeId, "expiry", null, null);
        Assert.False(noDate.Succeeded);
        Assert.Equal("expiry_required", noDate.Code);

        var withDate = await svc.AddAsync(actor, "شحم", "GRS-2", 3, 100m, 0, actor.OfficeId, "expiry", "2027-06-30", null);
        Assert.True(withDate.Succeeded, withDate.Error);
        Assert.Equal("expiry", withDate.Value!.TrackingType);
        Assert.Equal("2027-06-30", withDate.Value.ExpiryDate);

        var noBatch = await svc.AddAsync(actor, "فلتر", "FLT-9", 2, 50m, 0, actor.OfficeId, "batch", "2027-01-01", null);
        Assert.False(noBatch.Succeeded);
        Assert.Equal("batch_required", noBatch.Code);

        var withBatch = await svc.AddAsync(actor, "فلتر", "FLT-10", 2, 50m, 0, actor.OfficeId, "batch", "2027-01-01", "B-77");
        Assert.True(withBatch.Succeeded, withBatch.Error);
        Assert.Equal("B-77", withBatch.Value!.BatchNumber);

        var badDate = await svc.AddAsync(actor, "زيت", "OIL-9", 1, 10m, 0, actor.OfficeId, "expiry", "30/06/2027", null);
        Assert.False(badDate.Succeeded);
        Assert.Equal("invalid_expiry", badDate.Code);
    }

    [Fact(DisplayName = "باركود الصنف يربط ملصق الميزان بصنف حقيقي")]
    public async Task Barcode_Links_Scale_Label_To_Part()
    {
        var (fx, db, actor, svc) = await Setup();
        await using var _fx = fx; await using var _db = db;

        var part = await svc.AddAsync(actor, "جبنة رومي", "CHZ-1", 12, 210m, 3, actor.OfficeId,
            "none", null, null, "00123");
        Assert.True(part.Succeeded, part.Error);
        Assert.Equal("00123", part.Value!.Barcode);

        var byBarcode = await svc.FindByBarcodeAsync("00123");
        Assert.NotNull(byBarcode);
        Assert.Equal(part.Value.Id, byBarcode!.Id);
        Assert.Equal(12, byBarcode.Quantity);

        // البحث بالكود أيضًا يعمل، وغير الموجود يرجع فراغًا
        Assert.NotNull(await svc.FindByBarcodeAsync("CHZ-1"));
        Assert.Null(await svc.FindByBarcodeAsync("99999"));
        Assert.Null(await svc.FindByBarcodeAsync(""));
    }
}
