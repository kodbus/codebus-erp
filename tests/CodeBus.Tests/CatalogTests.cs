using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>سجلات الإعداد: البنوك · طرق الدفع · فئات العملاء · قوائم الأسعار — إضافة وتعطيل بلا حذف.</summary>
public class CatalogTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, Actor actor, CatalogService catalog)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 14, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "o", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new Actor(owner.Id, "o", Role.Owner, "اختبار"), new CatalogService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "البنوك: إضافة باسم فريد وتعطيل بدل الحذف، ورفض حساب غير موجود في الدليل")]
    public async Task Banks_Add_And_Toggle()
    {
        var (fx, db, actor, catalog) = await Setup();
        await using var _ = fx;
        var ok = await catalog.SaveBankAsync(actor, 0, "البنك الأهلي", "12345", null, null);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal("duplicate", (await catalog.SaveBankAsync(actor, 0, "البنك الأهلي", null, null, null)).Code);
        Assert.Equal("account_not_found", (await catalog.SaveBankAsync(actor, 0, "بنك آخر", null, "9999", null)).Code);
        Assert.True((await catalog.ToggleBankAsync(actor, ok.Value!.Id)).Succeeded);
        Assert.False((await catalog.BanksAsync()).Single().IsActive);
    }

    [Fact(DisplayName = "فئات العملاء وقوائم الأسعار: النسبة بين ٠ و١٠٠، والقائمة تُسند لفئة أو عميل")]
    public async Task Categories_And_PriceLists()
    {
        var (fx, db, actor, catalog) = await Setup();
        await using var _ = fx;
        var cat = await catalog.SaveCategoryAsync(actor, 0, "جملة", 10m);
        Assert.True(cat.Succeeded, cat.Error);
        Assert.Equal("invalid_percent", (await catalog.SaveCategoryAsync(actor, 0, "تجزئة", 150m)).Code);

        var list = await catalog.SavePriceListAsync(actor, 0, "سعر الجملة", cat.Value!.Id, null, 10m);
        Assert.True(list.Succeeded, list.Error);
        Assert.Equal(cat.Value.Id, list.Value!.CustomerCategoryId);
        Assert.Equal("customer_not_found", (await catalog.SavePriceListAsync(actor, 0, "قائمة عميل", null, 9999, 5m)).Code);
    }

    [Fact(DisplayName = "طرق الدفع: الأصل المحاسبي إلزامي وصحيح، والاسم فريد")]
    public async Task Payment_Methods()
    {
        var (fx, db, actor, catalog) = await Setup();
        await using var _ = fx;
        var ok = await catalog.SavePaymentMethodAsync(actor, 0, "فودافون كاش", "wallet");
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal("invalid_kind", (await catalog.SavePaymentMethodAsync(actor, 0, "طريقة غريبة", "bitcoin")).Code);
        Assert.Equal("duplicate", (await catalog.SavePaymentMethodAsync(actor, 0, "فودافون كاش", "wallet")).Code);
        Assert.Single(await catalog.PaymentMethodsAsync());
    }
}
