using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الموازنات (البند ١١): تبدأ فارغة، تُدخل من الشاشة، وتُقارَن بالمصروف الفعلي من اليومية.
/// </summary>
public class BudgetTests
{
    [Fact(DisplayName = "موازنة ١٠٠٠ مقابل صرف فعلي ٤٠٠ ⇒ فرق ٦٠٠ ونسبة استخدام ٤٠٪")]
    public async Task Compares_planned_with_actual()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), settings);
        var budgets = new BudgetService(db, fx.Clock);
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");

        // لا موازنات مبدئية.
        Assert.Empty(await budgets.CompareAsync("2026-12"));

        var set = await budgets.SetAsync(actor, "2026-12", "5010", 1000m, "وقود الشهر");
        Assert.True(set.Succeeded, set.Error);

        await accounting.AddEntryAsync(actor, "2026-12-10", "وقود",
            new List<(string, decimal, decimal, string?)> { ("5010", 400m, 0m, ""), ("1010", 0m, 400m, "") }, null);

        var rows = await budgets.CompareAsync("2026-12");
        var row = Assert.Single(rows);
        Assert.Equal("5010", row.AccountCode);
        Assert.Equal(1000m, row.Planned);
        Assert.Equal(400m, row.Actual);
        Assert.Equal(600m, row.Variance);
        Assert.Equal(40, row.UsedPercent);
    }

    [Fact(DisplayName = "تعديل موازنة الشهر نفسه يستبدل المبلغ ولا يكرر الصف")]
    public async Task Updating_same_month_replaces_amount()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var svc = new BudgetService(db, fx.Clock);
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");
        await svc.SetAsync(actor, "2026-12", "5020", 500m, null);
        await svc.SetAsync(actor, "2026-12", "5020", 800m, null);
        var rows = await svc.ListAsync("2026-12");
        var row = Assert.Single(rows);
        Assert.Equal(800m, row.PlannedAmount);
    }
}
