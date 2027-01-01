using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// خطابات الضمان (البند ١٢): لا إغلاق تلقائي بانتهاء التاريخ.
/// المنتهي غير المحرَّر يبقى في الالتزامات؛ وبعد «تم التحرير» يخرج.
/// </summary>
public class GuaranteeTests
{
    private static readonly DateTime Today = new(2026, 12, 25);

    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, GuaranteeService svc, FinancialStatementsService statements)> Setup()
    {
        var fx = new TestDb(Today.AddHours(9).ToUniversalTime());
        var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), settings);
        await accounting.AddEntryAsync(new Actor(1, "owner", Role.Owner, "اختبار"), "2026-12-20", "رصيد",
            new List<(string, decimal, decimal, string?)> { ("1010", 5000m, 0m, ""), ("3010", 0m, 5000m, "") }, null);
        return (fx, db, new GuaranteeService(db, fx.Clock), new FinancialStatementsService(db, fx.Clock));
    }

    [Fact(DisplayName = "خطاب منتهٍ لم يُحرَّر يبقى في التزامات الميزانية، وبعد التحرير يخرج")]
    public async Task Expired_unreleased_stays_in_liabilities()
    {
        var (fx, db, svc, statements) = await Setup();
        await using var _ = fx;
        await using var __ = db;
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");

        // خطاب انتهى أمس ولم يُحرَّر.
        var added = await svc.AddAsync(actor, "بنك مصر", "LG-1", "مصلحة الضرائب", 20000m,
            Today.AddMonths(-6), Today.AddDays(-1), null, null);
        Assert.True(added.Succeeded, added.Error);

        var sheetBefore = await statements.BalanceSheetAsync("2026-12-25");
        Assert.Equal(20000m, sheetBefore.ContingentGuarantees);
        Assert.True(sheetBefore.Balanced); // لا تختل موازنة الميزانية

        var list = await svc.ListAsync();
        var row = Assert.Single(list);
        Assert.True(row.IsExpired(Today));
        Assert.Equal("منتهٍ — ينتظر التحرير", row.StatusName(Today));
        Assert.Single(await svc.AlertsAsync());

        var released = await svc.ReleaseAsync(actor, row.Id, Today);
        Assert.True(released.Succeeded, released.Error);

        var sheetAfter = await statements.BalanceSheetAsync("2026-12-25");
        Assert.Equal(0m, sheetAfter.ContingentGuarantees);
        Assert.True(sheetAfter.Balanced);
        Assert.Empty(await svc.AlertsAsync());
    }

    [Fact(DisplayName = "تنبيه قبل الانتهاء بـ٣٠ يومًا، ولا تنبيه للخطاب البعيد أو المحرَّر")]
    public async Task Warns_thirty_days_before_expiry()
    {
        var (fx, db, svc, _) = await Setup();
        await using var _1 = fx;
        await using var _2 = db;
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");
        await svc.AddAsync(actor, "بنك مصر", "LG-SOON", "جهة", 1000m, Today.AddMonths(-2), Today.AddDays(10), null, null);
        await svc.AddAsync(actor, "بنك مصر", "LG-FAR", "جهة", 1000m, Today.AddMonths(-2), Today.AddDays(120), null, null);

        var alerts = await svc.AlertsAsync();
        var only = Assert.Single(alerts);
        Assert.Equal("LG-SOON", only.Number);
        Assert.Equal("قارب الانتهاء", only.StatusName(Today));
    }
}
