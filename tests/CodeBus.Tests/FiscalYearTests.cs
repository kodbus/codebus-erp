using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// السنة المالية والإغلاق (طلب المالك ٢٤ ديسمبر): قيد إغلاق واحد يصفّر الإيرادات والمصروفات،
/// وينقل النتيجة إلى «أرباح مرحّلة 3020»، ويقفل الدفتر — بلا تعديل أي قيد سابق.
/// </summary>
public class FiscalYearTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, AccountingService acc, FiscalYearService fy)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 14, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "ownerFY", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerFY", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var acc = new AccountingService(db, fx.Clock, audit, settings);
        var fy = new FiscalYearService(db, acc, audit, fx.Clock);
        return (fx, db, actor, acc, fy);
    }

    private static JournalEntry Entry(string date, string memo, params (string Code, decimal Dr, decimal Cr)[] lines)
    {
        var e = new JournalEntry { EntryDate = date, CreatedAtUtc = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc), Memo = memo, SourceType = "manual", CreatedBy = "اختبار", Reference = "JE-T" };
        foreach (var (c, dr, cr) in lines) e.Lines.Add(new JournalLine { AccountCode = c, Debit = dr, Credit = cr });
        return e;
    }

    [Fact(DisplayName = "إغلاق السنة: قيد واحد يصفّر الإيراد والمصروف وينقل الربح إلى 3020 ويقفل الدفتر")]
    public async Task Closing_Year_Transfers_Result_And_Locks()
    {
        var (fx, db, actor, acc, fy) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        db.JournalEntries.Add(Entry("2026-12-20", "بيع", ("1010", 1000m, 0m), ("4010", 0m, 1000m)));
        db.JournalEntries.Add(Entry("2026-12-21", "مصروف", ("5070", 400m, 0m), ("1010", 0m, 400m)));
        await db.SaveChangesAsync();

        var preview = await fy.PreviewAsync("2026");
        Assert.Equal(1000m, preview.TotalRevenue);
        Assert.Equal(400m, preview.TotalExpenses);
        Assert.Equal(600m, preview.Net);
        Assert.False(preview.Closed);

        var closed = await fy.CloseAsync(actor, "2026");
        Assert.True(closed.Succeeded, closed.Error);

        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.SourceType == FiscalYearService.SourceType);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Contains(lines, l => l.AccountCode == "4010" && l.Debit == 1000m);
        Assert.Contains(lines, l => l.AccountCode == "5070" && l.Credit == 400m);
        Assert.Contains(lines, l => l.AccountCode == FiscalYearService.RetainedEarnings && l.Credit == 600m);

        // الإيرادات والمصروفات صفرت بعد الإغلاق، والربح انتقل إلى حقوق الملكية
        var all = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(0m, all.Where(l => l.AccountCode == "4010").Sum(l => l.Credit - l.Debit));
        Assert.Equal(0m, all.Where(l => l.AccountCode == "5070").Sum(l => l.Debit - l.Credit));
        Assert.Equal(600m, all.Where(l => l.AccountCode == FiscalYearService.RetainedEarnings).Sum(l => l.Credit - l.Debit));

        Assert.Equal("2026-12-31", await acc.LockDateAsync());
        var again = await fy.CloseAsync(actor, "2026");
        Assert.False(again.Succeeded);
        Assert.Equal("already_closed", again.Code);
    }

    [Fact(DisplayName = "الميزانية تبقى متوازنة بعد الإغلاق (لا ربح مزدوج)")]
    public async Task Balance_Sheet_Stays_Balanced_After_Closing()
    {
        var (fx, db, actor, acc, fy) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        db.JournalEntries.Add(Entry("2026-12-20", "بيع نقدي", ("1010", 1000m, 0m), ("4010", 0m, 1000m)));
        db.JournalEntries.Add(Entry("2026-12-21", "مصروف", ("5070", 400m, 0m), ("1010", 0m, 400m)));
        db.JournalEntries.Add(Entry("2026-12-22", "رأس مال", ("1010", 500m, 0m), ("3010", 0m, 500m)));
        await db.SaveChangesAsync();

        var closed = await fy.CloseAsync(actor, "2026");
        Assert.True(closed.Succeeded, closed.Error);

        var svc = new FinancialStatementsService(db, fx.Clock);
        var bs = await svc.BalanceSheetAsync("2026-12-31");
        Assert.True(bs.Balanced, $"غير متوازنة بعد الإغلاق: {bs.TotalAssets} مقابل {bs.TotalLiabilitiesAndEquity}");
        Assert.Equal(0m, bs.NetProfit);              // النتيجة انتقلت إلى 3020
        Assert.Contains(bs.Equity, e => e.Code == FiscalYearService.RetainedEarnings && e.Amount == 600m);
    }

    [Fact(DisplayName = "قاعدة مقفولة: السنة المالية تبدأ ١ يناير وتنتهي ٣١ ديسمبر (قرار المالك ٢٩ ديسمبر)")]
    public async Task FiscalYear_StartsJanuaryFirst()
    {
        var (fx, db, actor, acc, fy) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        db.JournalEntries.Add(Entry("2026-06-15", "بيع", ("1010", 500m, 0m), ("4010", 0m, 500m)));
        await db.SaveChangesAsync();

        var r = await fy.PreviewAsync("2026");
        Assert.Equal("2026-01-01", r.FromDate);
        Assert.Equal("2027-01-01", r.ToDate);
        Assert.Equal(500m, r.TotalRevenue);          // قيد في منتصف السنة داخل المدى
        var other = await fy.PreviewAsync("2025");
        Assert.Equal(0, other.Entries);              // لا قيود في 2025
    }
}
