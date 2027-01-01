using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل تصحيح نسبة ردّ إلى خزينة مكتب البيع (أمر main ٢٨ ديسمبر):
/// لا يُعدَّل القيد الأصلي ولا تاريخه — عكس صريح على الخزينة الخطأ ثم إعادة تسجيل على الخزينة الصحيحة بتاريخ يوم التصحيح،
/// مع سطر تدقيق. ولا يُنفَّذ مرتين على الأصل نفسه، ولا على قيد ليس ردًّا، ولا على خزينة ليست 1010-xx.
/// </summary>
public class CashboxCorrectionTests
{
    private static (AccountingService svc, Actor owner, CodeBus.Core.Data.CodeBusDbContext db, TestDb fx) Make()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        var db = fx.CreateAsync().GetAwaiter().GetResult();
        var audit = new AuditService(db, fx.Clock);
        var svc = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var owner = new Actor(1, "owner", Role.Owner, "اختبار");
        return (svc, owner, db, fx);
    }

    private static async Task SeedAccountsAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        foreach (var (code, name, type, nature) in new[]
        {
            ("1010-37", "خزينة طهطا", "asset", "dr"),
            ("1010-38", "خزينة جهينة", "asset", "dr"),
            ("5070", "مردودات", "exp", "dr")
        })
        {
            if (await db.Accounts.AnyAsync(a => a.Code == code)) continue;
            db.Accounts.Add(new Account { Code = code, Name = name, Type = type, Nature = nature, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        }
        await db.SaveChangesAsync();
    }

    private static async Task<JournalEntry> SeedRefundAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx, string reference, string cashbox, decimal amount)
    {
        var entry = new JournalEntry
        {
            EntryDate = "2026-12-22", CreatedAtUtc = fx.Clock.UtcNow, Memo = "رد قيمة تذكرة T-20261221-E93932C6 - كرسي 3 - نقدي",
            SourceType = "refund", Reference = reference, CreatedBy = "owner"
        };
        entry.Lines.Add(new JournalLine { AccountCode = "5070", Debit = amount, Credit = 0m, Memo = "مردودات" });
        entry.Lines.Add(new JournalLine { AccountCode = cashbox, Debit = 0m, Credit = amount, Memo = "خزينة" });
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    [Fact(DisplayName = "تصحيح الخزينة: عكس على الخزينة الخطأ وإعادة تسجيل على الصحيحة، والأصل لا يتغيّر")]
    public async Task Correction_Reverses_And_Rerecords_Without_Touching_Original()
    {
        var (svc, owner, db, fx) = Make();
        await using var _fx = fx;
        await using var _db = db;
        await SeedAccountsAsync(db, fx);
        var original = await SeedRefundAsync(db, fx, "JE-T121", "1010-38", 370m);
        var originalDate = original.EntryDate;

        var res = await svc.CorrectRefundCashboxAsync(owner, "JE-T121", "1010-37", "تصحيح نسبة الخزينة إلى مكتب البيع");
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal("1010-38", res.Value.FromAccount);
        Assert.Equal("1010-37", res.Value.ToAccount);
        Assert.Equal(370m, res.Value.Amount);

        // الأصل كما هو: نفس التاريخ ونفس المبلغ ونفس السطور
        var after = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.Reference == "JE-T121");
        Assert.Equal(originalDate, after.EntryDate);
        Assert.Equal(370m, after.Lines.Single(l => l.AccountCode == "1010-38").Credit);

        // قيدان جديدان بتاريخ اليوم: عكس (مدين 1010-38) وإعادة (دائن 1010-37)
        var fix = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .Where(e => e.Reference.StartsWith("JE-FIX-JE-T121")).ToListAsync();
        Assert.Equal(2, fix.Count);
        Assert.All(fix, f => Assert.Equal("2026-12-28", f.EntryDate));
        Assert.Contains(fix, f => f.Lines.Any(l => l.AccountCode == "1010-38" && l.Debit == 370m));
        Assert.Contains(fix, f => f.Lines.Any(l => l.AccountCode == "1010-37" && l.Credit == 370m));
        Assert.All(fix, f => Assert.Equal(f.Lines.Sum(l => l.Debit), f.Lines.Sum(l => l.Credit)));

        // الأثر: خزينة الخطأ رجعت، والخزينة الصحيحة تحملت الردّ
        var net38 = await NetAsync(db, "1010-38");
        var net37 = await NetAsync(db, "1010-37");
        Assert.Equal(0m, net38);
        Assert.Equal(-370m, net37);

        // لا تصحيح ثانٍ لنفس الأصل
        var again = await svc.CorrectRefundCashboxAsync(owner, "JE-T121", "1010-37", "تكرار");
        Assert.False(again.Succeeded);
        Assert.Equal("already_fixed", again.Code);
    }

    [Fact(DisplayName = "تصحيح الخزينة: يرفض غير الردّ، ويرفض خزينة ليست 1010، ويسجّل سطر تدقيق")]
    public async Task Correction_Guards()
    {
        var (svc, owner, db, fx) = Make();
        await using var _fx = fx;
        await using var _db = db;
        await SeedAccountsAsync(db, fx);
        await SeedRefundAsync(db, fx, "JE-T200", "1010-38", 370m);

        var notCashbox = await svc.CorrectRefundCashboxAsync(owner, "JE-T200", "5070", null);
        Assert.False(notCashbox.Succeeded);
        Assert.Equal("bad_target", notCashbox.Code);

        var missing = await svc.CorrectRefundCashboxAsync(owner, "JE-NOPE", "1010-37", null);
        Assert.False(missing.Succeeded);
        Assert.Equal("not_found", missing.Code);

        var ok = await svc.CorrectRefundCashboxAsync(owner, "JE-T200", "1010-37", null);
        Assert.True(ok.Succeeded, ok.Error);
        var audit = await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("تصحيح نسبة الخزينة")).ToListAsync();
        Assert.Single(audit);
        Assert.Contains("JE-T200", audit[0].Details);
    }

    private static async Task<decimal> NetAsync(CodeBus.Core.Data.CodeBusDbContext db, string account)
    {
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.AccountCode == account).ToListAsync();
        return lines.Sum(l => l.Debit) - lines.Sum(l => l.Credit);
    }
}
