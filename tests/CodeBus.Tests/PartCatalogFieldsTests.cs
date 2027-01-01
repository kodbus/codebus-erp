using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٤: وحدة القياس والتصنيف والماركة حقول **اختيارية** على الصنف،
/// ولا تُفرض على الأصناف القائمة (تبقى بلا تصنيف حتى يُدخلها الموظف).
/// </summary>
public class PartCatalogFieldsTests
{
    [Fact(DisplayName = "صنف جديد بوحدة وتصنيف وماركة يُحفظ بها، وصنف بلا هذه الحقول يبقى فارغًا")]
    public async Task Optional_catalog_fields()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var svc = new PartService(db, fx.Clock, new AuditService(db, fx.Clock));
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var full = await svc.AddAsync(actor, "فلتر زيت", "F-1", 10, 120m, 3, null, null, null, null, null, default,
            unit: "قطعة", category: "فلاتر", brand: "مان");
        Assert.True(full.Succeeded, full.Error);

        var bare = await svc.AddAsync(actor, "سلك كهرباء", "W-1", 5, 20m);
        Assert.True(bare.Succeeded, bare.Error);

        var parts = await db.Parts.AsNoTracking().ToListAsync();
        var a = parts.Single(p => p.Name == "فلتر زيت");
        Assert.Equal("قطعة", a.Unit);
        Assert.Equal("فلاتر", a.Category);
        Assert.Equal("مان", a.Brand);

        var b = parts.Single(p => p.Name == "سلك كهرباء");
        Assert.Null(b.Unit);
        Assert.Null(b.Category);
        Assert.Null(b.Brand);
    }
}
