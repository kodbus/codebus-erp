using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>إعداد المحاسبة: الأرصدة الافتتاحية تُرفض إن لم تتوازن، وتُقبل مرة واحدة وتُعلَّم كمصدر «opening».</summary>
public class AccountingSettingsTests
{
    [Fact(DisplayName = "الأرصدة الافتتاحية: قيد غير متوازن يُرفض، والمتوازن يُقبل ويُعلَّم opening، والثاني يُمنع")]
    public async Task Opening_Balanced_Only_Once()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var settings = new SettingsService(db);
        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), settings);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var cash = AccountingService.Accounts[0].Code;
        var other = AccountingService.Accounts.First(a => a.Code != cash).Code;

        var unbalanced = await accounting.AddEntryAsync(actor, null, "أرصدة افتتاحية",
            new[] { (cash, 1000m, 0m, (string?)null), (other, 0m, 900m, (string?)null) });
        Assert.False(unbalanced.Succeeded);

        var balanced = await accounting.AddEntryAsync(actor, null, "أرصدة افتتاحية",
            new[] { (cash, 1000m, 0m, (string?)null), (other, 0m, 1000m, (string?)null) });
        Assert.True(balanced.Succeeded, balanced.Error);
        balanced.Value!.SourceType = "opening";
        await db.SaveChangesAsync();

        var opening = await db.JournalEntries.FirstAsync(e => e.SourceType == "opening");
        var lines = await db.JournalLines.Where(l => l.JournalEntryId == opening.Id).ToListAsync();
        Assert.Equal(1000m, lines.Sum(l => l.Debit));
        Assert.Equal(1000m, lines.Sum(l => l.Credit));
        Assert.Single(await db.JournalEntries.Where(e => e.SourceType == "opening").ToListAsync());
    }
}

/// <summary>
/// ربط الحسابات (قرار المالك ٢٤ ديسمبر): كل تصنيف مصروف له حسابه المستقل، والمردودات وحدها على 5070.
/// </summary>
public class ExpenseAccountMappingTests
{
    [Theory(DisplayName = "تصنيف المصروف يحدّد حسابه في القيد")]
    [InlineData("وقود", "5010")]
    [InlineData("صيانة", "5020")]
    [InlineData("قطع غيار", "5030")]
    [InlineData("إيجار", "5040")]
    [InlineData("أجور", "5050")]
    [InlineData("عام", "5060")]
    public void Expense_Category_Maps_To_Its_Account(string category, string account)
    {
        var m = new CodeBus.Core.Domain.TreasuryTransaction
        {
            Direction = CodeBus.Core.Domain.LedgerDirection.Out,
            Amount = 100m,
            Category = category,
            Description = "مصروف",
            OfficeId = 28
        };
        var (dr, cr, _) = CodeBus.Core.Services.TreasuryPostingService.Map(m, 28);
        Assert.Equal(account, dr);
        Assert.Equal(CodeBus.Core.Services.AccountingService.OfficeCashCode(28), cr);
    }

    [Fact(DisplayName = "المردودات تبقى على 5070 ولا تدخل حسابات المصروفات")]
    public void Refund_Stays_On_5070()
    {
        var m = new CodeBus.Core.Domain.TreasuryTransaction
        {
            Direction = CodeBus.Core.Domain.LedgerDirection.Out,
            Amount = 100m,
            Category = "إلغاء تذكرة",
            Description = "رد قيمة تذكرة",
            OfficeId = 28
        };
        var (dr, _, _) = CodeBus.Core.Services.TreasuryPostingService.Map(m, 28);
        Assert.Equal("5070", dr);
    }
}

/// <summary>إيراد الشحن له حساب مستقل 4020 (توحيد النسختين).</summary>
public class ShipmentRevenueAccountTests
{
    [Fact(DisplayName = "حركة شحن: نقدية مدين / 4020 إيرادات شحن دائن")]
    public void Shipment_Maps_To_4020()
    {
        var m = new CodeBus.Core.Domain.TreasuryTransaction
        {
            Direction = CodeBus.Core.Domain.LedgerDirection.In,
            Amount = 150m,
            Category = "شحن",
            Description = "شحنة",
            OfficeId = 28
        };
        var (dr, cr, _) = CodeBus.Core.Services.TreasuryPostingService.Map(m, 28);
        Assert.Equal(CodeBus.Core.Services.AccountingService.OfficeCashCode(28), dr);
        Assert.Equal("4020", cr);
    }

    [Fact(DisplayName = "رقم الإيجار والمرتبات واحد في كل مصادر الحسابات: 5040 إيجار و5050 مصروفات مرتبات")]
    public void Rent_And_Salary_Codes_Match_Everywhere()
    {
        var seed = CodeBus.Core.Services.AccountService.Seed.ToDictionary(x => x.Code, x => x.Name);
        var chart = CodeBus.Core.Services.AccountingService.Accounts.ToDictionary(x => x.Code, x => x.Name);
        Assert.Equal("إيجار", seed["5040"]);
        Assert.Equal("مصروفات مرتبات", seed["5050"]);
        Assert.Equal("5040", chart.First(a => a.Value.Contains("إيجار")).Key);
        Assert.Equal("5050", chart.First(a => a.Value.Contains("مرتبات")).Key);
        Assert.Equal("5050", CodeBus.Core.Services.PayrollService.SalaryAccount);
        Assert.Equal("5040", CodeBus.Core.Services.TreasuryPostingService.ExpenseAccountFor("إيجار"));
        Assert.Equal("5050", CodeBus.Core.Services.TreasuryPostingService.ExpenseAccountFor("مرتبات"));
    }

    [Theory(DisplayName = "أسماء وأرقام الدليل النهائي كما أمر المالك — لا تُغيَّر بلا أمره")]
    [InlineData("1010", "نقدية")]
    [InlineData("1012", "خزينة مكتب طهطا")]
    [InlineData("1020", "بنك")]
    [InlineData("1030", "محفظة إلكترونية")]
    [InlineData("1100", "ذمم مدينة (عملاء)")]
    [InlineData("3020", "أرباح مرحّلة")]
    [InlineData("4010", "إيراد تذاكر")]
    [InlineData("4020", "إيراد شحن")]
    [InlineData("5010", "وقود")]
    [InlineData("5020", "صيانة مركبات")]
    [InlineData("5030", "قطع غيار")]
    [InlineData("5040", "إيجار")]
    [InlineData("5050", "مصروفات مرتبات")]
    [InlineData("5060", "مصروفات إدارية")]
    [InlineData("5070", "مردودات")]
    public void Chart_Names_Match_Final_List(string code, string name)
    {
        var seed = CodeBus.Core.Services.AccountService.Seed.ToDictionary(x => x.Code, x => x.Name);
        var chart = CodeBus.Core.Services.AccountingService.Accounts.ToDictionary(x => x.Code, x => x.Name);
        Assert.Equal(name, seed[code]);
        Assert.Equal(name, chart[code]);
    }

    [Fact(DisplayName = "البنك 1020 وحده: لا يُستخدم 1012 للبنك في أي قائمة")]
    public void Bank_Is_1020_Only()
    {
        var seed = CodeBus.Core.Services.AccountService.Seed.ToDictionary(x => x.Code, x => x.Name);
        var chart = CodeBus.Core.Services.AccountingService.Accounts.ToDictionary(x => x.Code, x => x.Name);
        Assert.Equal("بنك", seed["1020"]);
        Assert.Equal("بنك", chart["1020"]);
        Assert.DoesNotContain("بنك", seed["1012"]);
        Assert.DoesNotContain("بنك", chart["1012"]);
        Assert.True(CodeBus.Core.Services.FinancialStatementsService.IsCash("1020"));
        Assert.Equal("5050", CodeBus.Core.Services.PayrollService.SalaryAccount);
    }
}
