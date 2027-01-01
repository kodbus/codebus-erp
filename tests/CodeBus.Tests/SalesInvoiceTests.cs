using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣١ — الفاتورة الضريبية: مستند مستقل عن التذكرة، برقم متسلسل لكل سنة،
/// وسطور تُحسب ضريبتها بنسبة الإعدادات، وإجمالي قبل الضريبة وضريبة وإجمالي مستحق.
/// </summary>
public class SalesInvoiceTests
{
    [Fact(DisplayName = "فاتورة ضريبية: ترقيم متسلسل وحساب الضريبة والإجمالي")]
    public async Task Invoice_Numbers_Sequentially_And_Computes_Tax()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "IV", Name = "مكتب الفواتير", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerIV", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerIV", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var svc = new SalesInvoiceService(db, fx.Clock, audit, settings);

        // قرار المالك ٢٥ ديسمبر: النسبة الافتراضية صفر حتى يضبطها المالك أو محاسبه.
        Assert.Equal(0m, await svc.DefaultTaxPercentAsync());

        var first = await svc.CreateAsync(actor, office.Id, "شركة النور", "123-456-789", "01000000000",
            new List<SalesInvoiceService.LineInput>
            {
                new() { Description = "تذاكر رحلة طهطا", Quantity = 3, UnitPrice = 100m, Discount = 0m },
                new() { Description = "شحن طرود", Quantity = 1, UnitPrice = 250m, Discount = 50m }
            }, 14m, null, null, null);
        Assert.True(first.Succeeded, first.Error);
        var inv = first.Value!;
        Assert.Equal("INV-2026-0001", inv.Number);
        Assert.Equal(500m, inv.SubTotal);      // ٣٠٠ + ٢٠٠
        Assert.Equal(70m, inv.TaxTotal);       // ١٤٪
        Assert.Equal(570m, inv.GrandTotal);

        // فاتورة ثانية بنسبة مختلفة
        var second = await svc.CreateAsync(actor, office.Id, "عميل آخر", null, null,
            new List<SalesInvoiceService.LineInput> { new() { Description = "خدمة", Quantity = 2, UnitPrice = 100m } },
            5m, null, null, null);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal("INV-2026-0002", second.Value!.Number);
        Assert.Equal(200m, second.Value.SubTotal);
        Assert.Equal(10m, second.Value.TaxTotal);
        Assert.Equal(210m, second.Value.GrandTotal);

        // مرفوضات
        Assert.False((await svc.CreateAsync(actor, office.Id, "", null, null,
            new List<SalesInvoiceService.LineInput> { new() { Description = "x", Quantity = 1, UnitPrice = 10m } }, null, null, null, null)).Succeeded);
        Assert.False((await svc.CreateAsync(actor, office.Id, "عميل", null, null,
            new List<SalesInvoiceService.LineInput>(), null, null, null, null)).Succeeded);

        // القائمة تُرجع الفاتورتين بسطورهما
        var list = await svc.ListAsync(actor);
        Assert.Equal(2, list.Count);
        Assert.Equal(2, list.Single(i => i.Number == "INV-2026-0001").Lines.Count);
    }
}
