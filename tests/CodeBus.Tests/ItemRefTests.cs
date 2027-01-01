using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٤ — قوائم الأصناف: تصنيف/ماركة/وحدة/نوع مخزن، بلا اسم مكرر داخل نفس القائمة، والتعطيل بدل الحذف.
/// </summary>
public class ItemRefTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, ItemRefService Svc)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 15, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "IR", Name = "مكتب الأصناف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerIR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerIR", Role.Owner, "اختبار", office.Id);
        return (fx, db, actor, new ItemRefService(db, fx.Clock, new AuditService(db, fx.Clock)));
    }

    [Fact(DisplayName = "قوائم الأصناف: إضافة في كل نوع، منع التكرار، والتعطيل بدل الحذف")]
    public async Task ItemRefs_Add_Dedupe_And_Deactivate()
    {
        var (fx, db, actor, svc) = await Setup();
        await using var _fx = fx; await using var _db = db;

        Assert.True((await svc.SaveAsync(actor, 0, "category", "قطع غيار", null, null)).Succeeded);
        Assert.True((await svc.SaveAsync(actor, 0, "brand", "بوش", null, null)).Succeeded);
        var unit = await svc.SaveAsync(actor, 0, "unit", "لتر", null, null);
        Assert.True(unit.Succeeded, unit.Error);
        Assert.True((await svc.SaveAsync(actor, 0, "warehouse", "مخزن رئيسي", null, null)).Succeeded);

        // نفس الاسم في نفس القائمة مرفوض، وفي قائمة أخرى مقبول
        var dup = await svc.SaveAsync(actor, 0, "unit", "لتر", null, null);
        Assert.False(dup.Succeeded);
        Assert.Equal("duplicate", dup.Code);
        Assert.True((await svc.SaveAsync(actor, 0, "category", "لتر", null, null)).Succeeded);

        // اسم قصير مرفوض
        Assert.False((await svc.SaveAsync(actor, 0, "unit", "x", null, null)).Succeeded);

        // التعطيل بدل الحذف
        var off = await svc.SaveAsync(actor, unit.Value!.Id, "unit", "لتر", null, false);
        Assert.True(off.Succeeded, off.Error);
        Assert.False(off.Value!.IsActive);
        var units = await svc.ListAsync("unit");
        Assert.Single(units);
        Assert.False(units[0].IsActive);
    }
}
