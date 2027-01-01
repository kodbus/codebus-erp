using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الأصول والإهلاك (البند ٨): قسط ثابت شهري، يبدأ من شهر التسجيل، لا إهلاك رجعي،
/// والمجمع لا يتجاوز التكلفة. القيد: مدين 5100 / دائن 1290.
/// </summary>
public class FixedAssetTests
{
    private static FixedAsset Asset(decimal cost, DateTime registered, string category = FixedAssetCategories.Bus)
        => new() { Name = "حافلة اختبار", Category = category, Cost = cost, RegisteredAtUtc = registered, OfficeId = 1, IsActive = true };

    [Fact(DisplayName = "أصل ١٠٠٬٠٠٠ بنسبة ٢٠٪ ⇒ ١٬٦٦٦٫٦٧ شهريًا والقيد مدين 5100 / دائن 1290")]
    public async Task Depreciation_posts_monthly_and_balances()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var asset = Asset(100_000m, new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc));
        db.Add(asset);
        await db.SaveChangesAsync();

        var svc = new FixedAssetService(db, new SettingsService(db), new AuditService(db, fx.Clock), fx.Clock);
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");
        var posted = await svc.PostMonthAsync(actor, "2026-12");
        Assert.True(posted.Succeeded, posted.Error);
        Assert.Equal(1, posted.Value);

        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstAsync(e => e.SourceType == FixedAssetService.SourceType);
        Assert.Equal(1666.67m, entry.Lines.Single(l => l.AccountCode == "5100").Debit);
        Assert.Equal(1666.67m, entry.Lines.Single(l => l.AccountCode == "1290").Credit);
        Assert.Equal(1666.67m, asset.AccumulatedDepreciation);
        Assert.Equal("2026-12", asset.LastDepreciatedMonth);

        // الشهر نفسه لا يُرحَّل مرتين.
        var again = await svc.PostMonthAsync(actor, "2026-12");
        Assert.Equal(0, again.Value);
    }

    [Fact(DisplayName = "لا إهلاك رجعي: شهر قبل تسجيل الأصل لا يُرحَّل عنه شيء")]
    public async Task No_retroactive_depreciation()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        db.Add(Asset(50_000m, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
        var svc = new FixedAssetService(db, new SettingsService(db), new AuditService(db, fx.Clock), fx.Clock);
        var posted = await svc.PostMonthAsync(new Actor(1, "owner", Role.Owner, "اختبار"), "2026-11");
        Assert.Equal(0, posted.Value);
        Assert.False(await db.JournalEntries.AsNoTracking().AnyAsync(e => e.SourceType == FixedAssetService.SourceType));
    }

    [Fact(DisplayName = "المجمع لا يتجاوز التكلفة: آخر قسط يُقصّ إلى المتبقي ثم يتوقف الإهلاك")]
    public async Task Accumulated_never_exceeds_cost()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        // ١٠٠٬٠٠٠ بنسبة ٢٠٪ = ١٢ شهرًا × ١٬٦٦٦٫٦٧؛ نبدأ من شهر ١ ونجعل المجمع ٩٩٬٥٠٠ قبل الشهر الأخير.
        var asset = Asset(100_000m, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        asset.AccumulatedDepreciation = 99_500m;
        asset.LastDepreciatedMonth = "2026-12";
        db.Add(asset);
        await db.SaveChangesAsync();

        var svc = new FixedAssetService(db, new SettingsService(db), new AuditService(db, fx.Clock), fx.Clock);
        var posted = await svc.PostMonthAsync(new Actor(1, "owner", Role.Owner, "اختبار"), "2027-01");
        Assert.Equal(1, posted.Value);
        Assert.Equal(100_000m, asset.AccumulatedDepreciation); // 500 فقط، لا 1,666.67

        var after = await svc.PostMonthAsync(new Actor(1, "owner", Role.Owner, "اختبار"), "2027-02");
        Assert.Equal(0, after.Value);
        Assert.Equal(100_000m, asset.AccumulatedDepreciation);
    }

    [Fact(DisplayName = "النسب تُقرأ من الإعدادات: تغيير النسبة يغيّر القسط")]
    public async Task Rates_come_from_settings()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        await settings.SetAsync(FixedAssetService.RateKey(FixedAssetCategories.Building), "5");
        var svc = new FixedAssetService(db, settings, new AuditService(db, fx.Clock), fx.Clock);
        Assert.Equal(5m, await svc.RateAsync(FixedAssetCategories.Building));
        Assert.Equal(20m, await svc.RateAsync(FixedAssetCategories.Bus)); // الافتراضي
        Assert.Equal(1_000m, FixedAssetService.MonthlyAmount(240_000m, 5m));
    }
}
