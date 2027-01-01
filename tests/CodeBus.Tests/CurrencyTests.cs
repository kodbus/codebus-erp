using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// العملات (البند ٩): الجنيه المصري أساسي وحده. إضافة عملة أخرى لاحقًا
/// لا تغيّر أي رقم في القوائم القائمة، لأن كل القيود تُحسب بالعملة الأساسية.
/// </summary>
public class CurrencyTests
{
    [Fact(DisplayName = "العملة الأساسية جنيه مصري، وتُضاف مرة واحدة فقط")]
    public async Task Base_currency_is_egyptian_pound_and_unique()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var svc = new CurrencyService(db, fx.Clock);
        var first = await svc.EnsureBaseAsync();
        Assert.Equal("EGP", first.Code);
        Assert.True(first.IsBase);
        Assert.Equal(1m, first.RateToBase);
        var again = await svc.EnsureBaseAsync();
        Assert.Equal(first.Id, again.Id);
        var list = await svc.ListAsync();
        Assert.Single(list);
    }

    [Fact(DisplayName = "إضافة عملة أجنبية لاحقًا لا تغيّر أرقام القوائم القائمة")]
    public async Task Adding_foreign_currency_does_not_change_statements()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var svc = new CurrencyService(db, fx.Clock);
        await svc.EnsureBaseAsync();

        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), new SettingsService(db));
        var statements = new FinancialStatementsService(db, fx.Clock);
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");

        await accounting.AddEntryAsync(actor, "2026-12-20", "إيراد اختبار",
            new List<(string, decimal, decimal, string?)> { ("1010", 1000m, 0m, "اختبار"), ("4010", 0m, 1000m, "اختبار") }, null);

        var before = await statements.IncomeStatementAsync("2026-12-01", "2027-01-01");
        db.Add(new Currency { Code = "USD", Name = "دولار أمريكي", IsBase = false, RateToBase = 50m, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();
        var after = await statements.IncomeStatementAsync("2026-12-01", "2027-01-01");

        Assert.Equal(before.TotalRevenue, after.TotalRevenue);
        Assert.Equal(before.NetProfit, after.NetProfit);
        Assert.Equal(1000m, after.TotalRevenue);
    }
}
