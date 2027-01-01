using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الضرائب (البند ٧): لا نسبة مفروضة، ولا ضريبة على أي مستند قبل تفعيل المالك.
/// وبعد التفعيل: الضريبة سطر مستقل على حسابها، والإيراد لا يتضخم بها.
/// </summary>
public class TaxTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, TaxService tax, SettingsService settings)> Setup()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        return (fx, db, new TaxService(db, settings, fx.Clock), settings);
    }

    [Fact(DisplayName = "بلا تفعيل: الضريبة صفر على أي مبلغ")]
    public async Task No_tax_until_enabled()
    {
        var (fx, db, tax, _) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        await tax.SaveAsync(new Actor(1, "owner", Role.Owner, "اختبار"), "قيمة مضافة", 14m, "2020", true);

        var applied = await tax.ApplyAsync("shipment", 1140m);
        Assert.False(applied.HasTax);
        Assert.Equal(0m, applied.TaxAmount);
        Assert.Equal("", await tax.TaxNumberAsync()); // الرقم الضريبي فارغ افتراضيًا ولا يمنع شيئًا
    }

    [Fact(DisplayName = "بعد تفعيل ١٤٪ على الشحن: الضريبة سطر مستقل والإيراد ١٠٠٠ لا ١١٤٠")]
    public async Task Enabled_tax_splits_revenue_and_tax()
    {
        var (fx, db, tax, _) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");
        await tax.SaveAsync(actor, "قيمة مضافة", 14m, "2020", true);
        await tax.SetEnabledAsync("shipment", true);

        var applied = await tax.ApplyAsync("shipment", 1140m);
        Assert.True(applied.HasTax);
        Assert.Equal(140m, applied.TaxAmount);
        Assert.Equal("2020", applied.AccountCode);

        // مكتب حقيقي: القاعدة ترفض حركة خزينة على مكتب غير موجود (أمر main ٢٥ ديسمبر).
        var office = new Office { Code = "TX-1", Name = "مكتب ضريبة", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        // حركة شحن ١١٤٠ على الحيّة: قيد واحد، دائن 4020 = 1000، دائن 2020 = 140.
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 1140m,
            Method = "cash", Category = "شحن", Description = "شحن اختبار", UserId = 1, OfficeId = office.Id
        });
        await db.SaveChangesAsync();

        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType);
        Assert.Equal(1000m, entry.Lines.Single(l => l.AccountCode == "4020").Credit);
        Assert.Equal(140m, entry.Lines.Single(l => l.AccountCode == "2020").Credit);
        Assert.Equal(1140m, entry.Lines.Sum(l => l.Debit));
        Assert.Equal(1140m, entry.Lines.Sum(l => l.Credit));
    }
}
