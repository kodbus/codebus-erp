using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٣: التحويل بين المخازن حركة جديدة بين مخزنَي مكتبين —
/// الإجمالي لا يتغيّر، ولا يُرحَّل أي رصيد قائم.
/// </summary>
public class PartTransferTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, PartService svc, Actor actor, int partId)> Setup()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var svc = new PartService(db, fx.Clock, new AuditService(db, fx.Clock));
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var added = await svc.AddAsync(actor, "فلتر زيت", "F-1", 10, 120m, 2, officeId: 1);
        Assert.True(added.Succeeded, added.Error);
        return (fx, db, svc, actor, added.Value!.Id);
    }

    [Fact(DisplayName = "تحويل ٤ من مخزن مكتب ١ إلى مكتب ٢ ⇒ ٦ و٤ والإجمالي ١٠ كما هو")]
    public async Task Transfer_moves_stock_without_changing_total()
    {
        var (fx, db, svc, actor, partId) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;

        var before = (await db.Parts.AsNoTracking().SumAsync(p => p.Quantity));
        var result = await svc.TransferAsync(actor, partId, toOfficeId: 2, quantity: 4, note: "طلب مكتب");
        Assert.True(result.Succeeded, result.Error);

        var source = await db.Parts.AsNoTracking().SingleAsync(p => p.Id == partId);
        var target = await db.Parts.AsNoTracking().SingleAsync(p => p.OfficeId == 2);
        Assert.Equal(6, source.Quantity);
        Assert.Equal(4, target.Quantity);
        Assert.Equal("فلتر زيت", target.Name);
        Assert.Equal(before, await db.Parts.AsNoTracking().SumAsync(p => p.Quantity)); // الإجمالي ثابت

        var moves = await db.PartMoves.AsNoTracking().ToListAsync();
        Assert.Contains(moves, m => m.Type == "out" && m.Quantity == 4);
        Assert.Contains(moves, m => m.Type == "in" && m.Quantity == 4);
    }

    [Fact(DisplayName = "تحويل أكبر من المتاح يُرفض، والتحويل إلى نفس المكتب يُرفض")]
    public async Task Invalid_transfers_are_rejected()
    {
        var (fx, db, svc, actor, partId) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        Assert.False((await svc.TransferAsync(actor, partId, 2, 50, null)).Succeeded);
        Assert.False((await svc.TransferAsync(actor, partId, 1, 1, null)).Succeeded);
        Assert.Equal(10, (await db.Parts.AsNoTracking().SingleAsync(p => p.Id == partId)).Quantity);
    }
}
