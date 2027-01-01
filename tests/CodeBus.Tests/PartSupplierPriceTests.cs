using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة هـ (أمر المالك ٢٨ ديسمبر): سعر القطعة عند أكثر من مورد — الأرخص يُعلَن مع الفرق،
/// وتحديث سعر مورد لا ينشئ سطرًا ثانيًا ولا يحذف القديم.
/// </summary>
public class PartSupplierPriceTests
{
    [Fact(DisplayName = "هـ: الأرخص من ثلاثة موردين مع الفرق حتى الأغلى")]
    public void Cheapest_With_Spread()
    {
        var prices = new[]
        {
            new PartSupplierPrice { PartId = 1, SupplierName = "النور", UnitPrice = 320m },
            new PartSupplierPrice { PartId = 1, SupplierName = "الأمانة", UnitPrice = 280m },
            new PartSupplierPrice { PartId = 1, SupplierName = "السلام", UnitPrice = 300m }
        };
        var best = PartPriceService.Cheapest(prices)!;
        Assert.Equal("الأمانة", best.SupplierName);
        Assert.Equal(280m, best.UnitPrice);
        Assert.Equal(40m, best.Spread);
        Assert.Null(PartPriceService.Cheapest(Array.Empty<PartSupplierPrice>()));
    }

    [Fact(DisplayName = "هـ: تحديث سعر المورد نفسه يحدّث السطر ويكتب سطر تدقيق")]
    public async Task Update_Same_Supplier_No_Duplicate()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 5, 30, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "PS1", Name = "مكتب السعر", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerPS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerPS", Role.Owner, "اختبار", office.Id);
        var part = new Part { Name = "طرمبة ماء", UnitPrice = 300m, Quantity = 1, OfficeId = office.Id, IsActive = true };
        db.Parts.Add(part);
        await db.SaveChangesAsync();

        var svc = new PartPriceService(db, fx.Clock, new AuditService(db, fx.Clock));
        Assert.True((await svc.SaveAsync(actor, part.Id, "النور", 320m)).Succeeded);
        Assert.True((await svc.SaveAsync(actor, part.Id, "النور", 290m)).Succeeded);

        var rows = await db.PartSupplierPrices.AsNoTracking().Where(p => p.PartId == part.Id).ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal(290m, row.UnitPrice);
        Assert.Equal(2, (await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "Part" && a.EntityId == part.Id.ToString()).ToListAsync()).Count);
    }
}
