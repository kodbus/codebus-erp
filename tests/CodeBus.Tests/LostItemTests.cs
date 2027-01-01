using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// سجل المفقودات (أمر المالك ٢٥ ديسمبر): مستند لكل غرض برقم متسلسل، ومتابعة حتى التسليم أو الإعدام،
/// ولا تسليم مرتين ولا حذف — الحالة تتغير ويبقى المستند.
/// </summary>
public class LostItemTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, LostItemService Svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "LI1", Name = "مكتب مفقودات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "liOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "liOwner", Role.Owner, "اختبار", office.Id);
        return (fx, db, actor, new LostItemService(db, fx.Clock, new AuditService(db, fx.Clock)));
    }

    [Fact(DisplayName = "تسجيل غرض: رقم مستند متسلسل LI- بتاريخ العثور وحالة مسجَّل")]
    public async Task Creates_document_with_sequential_number()
    {
        var (fx, db, actor, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var a = await svc.CreateAsync(actor, new LostItemService.CreateInput("حقيبة سوداء", fx.Clock.UtcNow, null, "حافلة 12", null, null, "خزنة المكتب", "السائق أحمد", null));
        Assert.True(a.Succeeded, a.Error);
        Assert.StartsWith("LI-20261225-", a.Value!.Number);
        Assert.EndsWith("0001", a.Value!.Number);
        Assert.Equal(LostItemStatus.Registered, a.Value!.Status);

        var b = await svc.CreateAsync(actor, new LostItemService.CreateInput("محفظة بنية", fx.Clock.UtcNow, null, "حافلة 12", null, null, null, null, null));
        Assert.True(b.Succeeded, b.Error);
        Assert.EndsWith("0002", b.Value!.Number);
    }

    [Fact(DisplayName = "التسليم مرة واحدة: التسليم الثاني يُرفض، والمستند يبقى بحالته واسم المستلم")]
    public async Task Deliver_once_only()
    {
        var (fx, db, actor, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var item = (await svc.CreateAsync(actor, new LostItemService.CreateInput("هاتف", fx.Clock.UtcNow, null, null, null, null, null, null, null))).Value!;

        var first = await svc.DeliverAsync(actor, item.Id, "محمود الراكب", "01000000000");
        Assert.True(first.Succeeded, first.Error);
        var second = await svc.DeliverAsync(actor, item.Id, "شخص آخر", null);
        Assert.False(second.Succeeded);
        Assert.Equal("already_closed", second.Code);

        var saved = await db.LostItems.AsNoTracking().SingleAsync(l => l.Id == item.Id);
        Assert.Equal(LostItemStatus.Delivered, saved.Status);
        Assert.Equal("محمود الراكب", saved.ReceiverName);
        Assert.NotNull(saved.DeliveredAtUtc);
    }

    [Fact(DisplayName = "البحث: بالحالة والوصف، والإعدام لا يحذف المستند")]
    public async Task Search_and_dispose()
    {
        var (fx, db, actor, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var bag = (await svc.CreateAsync(actor, new LostItemService.CreateInput("حقيبة زرقاء", fx.Clock.UtcNow, null, null, null, null, null, null, null))).Value!;
        var phone = (await svc.CreateAsync(actor, new LostItemService.CreateInput("هاتف أبيض", fx.Clock.UtcNow, null, null, null, null, null, null, null))).Value!;
        await svc.DeliverAsync(actor, phone.Id, "راكب", null);

        var registered = await svc.ListAsync(null, "Registered");
        Assert.Single(registered);
        Assert.Equal("حقيبة زرقاء", registered[0].Description);

        var byTerm = await svc.ListAsync(null, null, null, null, "أبيض");
        Assert.Single(byTerm);
        Assert.Equal(phone.Id, byTerm[0].Id);

        var disp = await svc.DeliverAsync(actor, bag.Id, string.Empty, null, dispose: true, note: "تلف بعد ٩٠ يومًا");
        Assert.True(disp.Succeeded, disp.Error);
        var all = await svc.ListAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal(LostItemStatus.Disposed, all.Single(x => x.Id == bag.Id).Status);
    }
}
