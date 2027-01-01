using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الشركات (البند ١٠): شركة واحدة الآن، والبنية تسمح بالإضافة.
/// كل قيد يُختم بشركته، وقوائم الشركة الأولى لا تتغيّر عند وجود قيود لشركة ثانية.
/// </summary>
public class CompanyTests
{
    [Fact(DisplayName = "الشركة الأساسية واحدة، والقيود الجديدة تُختم بها تلقائيًا")]
    public async Task Base_company_is_unique_and_entries_are_stamped()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        var svc = new CompanyService(db, settings, fx.Clock);
        var baseCompany = await svc.EnsureBaseAsync();
        Assert.True(baseCompany.IsBase);
        Assert.Equal(baseCompany.Id, await svc.EnsureBaseAsync().ContinueWith(t => t.Result.Id));
        Assert.Equal(baseCompany.Id, await svc.ActiveCompanyIdAsync());

        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), settings);
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");
        await accounting.AddEntryAsync(actor, "2026-12-20", "قيد اختبار",
            new List<(string, decimal, decimal, string?)> { ("1010", 500m, 0m, ""), ("4010", 0m, 500m, "") }, null);

        var entry = await db.JournalEntries.AsNoTracking().FirstAsync();
        Assert.Equal(baseCompany.Id, entry.CompanyId);
    }

    [Fact(DisplayName = "أرقام شركتين لا تختلط: قوائم الشركة الأولى تعرض قيودها فقط")]
    public async Task Statements_are_scoped_per_company()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        var companies = new CompanyService(db, settings, fx.Clock);
        var first = await companies.EnsureBaseAsync();
        var second = new Company { Code = "C2", Name = "شركة ثانية", IsBase = false, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Add(second);
        await db.SaveChangesAsync();

        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), settings);
        var statements = new FinancialStatementsService(db, fx.Clock);
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");

        await accounting.AddEntryAsync(actor, "2026-12-20", "إيراد الشركة الأولى",
            new List<(string, decimal, decimal, string?)> { ("1010", 1000m, 0m, ""), ("4010", 0m, 1000m, "") }, null);
        await accounting.AddEntryAsync(actor, "2026-12-21", "إيراد الشركة الثانية",
            new List<(string, decimal, decimal, string?)> { ("1010", 7000m, 0m, ""), ("4010", 0m, 7000m, "") }, null);

        // اضبط قيد الشركة الثانية يدويًا (المسار العادي يختم بالأساسية).
        var secondEntry = await db.JournalEntries.AsNoTracking().OrderByDescending(e => e.Id).FirstAsync();
        await db.Database.ExecuteSqlRawAsync($"UPDATE JournalEntries SET CompanyId = {second.Id} WHERE Id = {secondEntry.Id}");
        Assert.Equal(7000m, (await statements.IncomeStatementAsync("2026-12-01", "2027-01-01", default, second.Id)).TotalRevenue);
        Assert.Equal(1000m, (await statements.IncomeStatementAsync("2026-12-01", "2027-01-01", default, first.Id)).TotalRevenue);
        Assert.Equal(8000m, (await statements.IncomeStatementAsync("2026-12-01", "2027-01-01")).TotalRevenue);
        Assert.NotEqual(0, secondEntry.Id);
    }
}
