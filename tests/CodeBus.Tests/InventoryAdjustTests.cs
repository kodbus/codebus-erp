using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٣ — جرد وتسوية: الفرق يُقيَّد حركة تسوية بسببه، والمطابق يُرفض، والسبب مطلوب، والكمية السالبة مرفوضة.
/// </summary>
public class InventoryAdjustTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, PartService Svc, int PartId)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 16, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "IV", Name = "مكتب المخزن", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerIV", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerIV", Role.Owner, "اختبار", office.Id);
        var svc = new PartService(db, fx.Clock, new AuditService(db, fx.Clock));
        var part = await svc.AddAsync(actor, "فلتر زيت", "FLT-1", 10, 50m, 2, office.Id);
        Assert.True(part.Succeeded, part.Error);
        return (fx, db, actor, svc, part.Value!.Id);
    }

    [Fact(DisplayName = "تسوية جرد: فرق ناقص أو زائد يُقيَّد حركة، والمطابق والسبب الناقص مرفوضان")]
    public async Task Adjust_Records_Difference()
    {
        var (fx, db, actor, svc, partId) = await Setup();
        await using var _fx = fx; await using var _db = db;

        var short_ = await svc.AdjustAsync(actor, partId, 7, "تلف أثناء التخزين");
        Assert.True(short_.Succeeded, short_.Error);
        Assert.Equal(7, short_.Value!.Quantity);
        var moves = await svc.MovesAsync();
        Assert.Contains(moves, m => m.PartId == partId && m.Type == "adjust" && m.Note!.Contains("تلف"));

        var over = await svc.AdjustAsync(actor, partId, 9, "خطأ إدخال سابق");
        Assert.True(over.Succeeded, over.Error);
        Assert.Equal(9, over.Value!.Quantity);

        var same = await svc.AdjustAsync(actor, partId, 9, "جرد مطابق");
        Assert.False(same.Succeeded);
        Assert.Equal("no_difference", same.Code);

        Assert.False((await svc.AdjustAsync(actor, partId, -1, "خطأ")).Succeeded);
        Assert.False((await svc.AdjustAsync(actor, partId, 5, "")).Succeeded);
    }
}
