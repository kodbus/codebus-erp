using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل تصحيح مركز تكلفة قيد (أمر main ٢٨ ديسمبر): الأصل لا يُعدَّل ولا تاريخه،
/// ويُضاف قيد إعادة تصنيف بنفس المبلغ على نفس الحساب بمركز التكلفة الصحيح بتاريخ يوم التصحيح،
/// مربوط بمرجع الأصل، مع سطر تدقيق. الأرصدة لا تتغيّر، ولا يُنفَّذ مرتين.
/// </summary>
public class CostCenterCorrectionTests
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

    private static async Task SeedFuelAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx, string reference, decimal amount)
    {
        foreach (var (code, name) in new[] { ("5080", "وقود وزيوت"), ("1010-28", "خزينة بتروآب") })
        {
            if (await db.Accounts.AnyAsync(a => a.Code == code)) continue;
            db.Accounts.Add(new Account { Code = code, Name = name, Type = code.StartsWith("1") ? "asset" : "exp", Nature = "dr", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        }
        await db.SaveChangesAsync();
        var entry = new JournalEntry
        {
            EntryDate = "2026-12-27", CreatedAtUtc = fx.Clock.UtcNow, Memo = "وقود حافلة 734 - بتروآب",
            SourceType = "petroapp", Reference = reference, CreatedBy = "owner"
        };
        entry.Lines.Add(new JournalLine { AccountCode = "5080", Debit = amount, Credit = 0m, Memo = "وقود" });
        entry.Lines.Add(new JournalLine { AccountCode = "1010-28", Debit = 0m, Credit = amount, Memo = "خزينة" });
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();
    }

    private static async Task<decimal> Balance5080Async(AccountingService svc)
    {
        var tb = await svc.TrialBalanceAsync();
        return tb.Rows.Where(r => r.Code == "5080").Sum(r => r.Balance);
    }

    [Fact(DisplayName = "تصحيح مركز التكلفة: قيد إعادة تصنيف بنفس المبلغ ومركز صحيح، والأصل كما هو، والأرصدة لا تتغيّر")]
    public async Task Retag_Adds_Classification_Entry_Without_Changing_Balances()
    {
        var (svc, owner, db, fx) = Make();
        await using var _fx = fx;
        await using var _db = db;
        await SeedFuelAsync(db, fx, "JE-CEF7B690", 1800m);

        var before = await Balance5080Async(svc);
        var res = await svc.RetagCostCenterAsync(owner, "JE-CEF7B690", "حافلة 734");
        Assert.True(res.Succeeded, res.Error);

        var original = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstAsync(e => e.Reference == "JE-CEF7B690");
        Assert.Equal("2026-12-27", original.EntryDate);
        Assert.Equal(1800m, original.Lines.Sum(l => l.Debit));

        var fix = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstAsync(e => e.Reference == "JE-CC-JE-CEF7B690");
        Assert.Equal("2026-12-28", fix.EntryDate);
        Assert.Equal("حافلة 734", fix.CostCenter);
        Assert.Equal("JE-CEF7B690", fix.SourceId);
        Assert.Equal(1800m, fix.Lines.Sum(l => l.Debit));
        Assert.Equal(fix.Lines.Sum(l => l.Debit), fix.Lines.Sum(l => l.Credit));
        Assert.Contains(fix.Lines, l => l.AccountCode == "5080" && l.Debit == 1800m);

        var after = await Balance5080Async(svc);
        Assert.Equal(before, after);

        var second = await svc.RetagCostCenterAsync(owner, "JE-CEF7B690", "حافلة 734");
        Assert.False(second.Succeeded);
        Assert.Equal("already_fixed", second.Code);
    }

    [Fact(DisplayName = "تصحيح مركز التكلفة: يرفض مرجعًا غير موجود ومركز تكلفة فارغًا")]
    public async Task Retag_Rejects_Missing_Reference_And_Empty_CostCenter()
    {
        var (svc, owner, db, fx) = Make();
        await using var _fx = fx;
        await using var _db = db;
        await SeedFuelAsync(db, fx, "JE-BB132E1D", 900m);

        var noCc = await svc.RetagCostCenterAsync(owner, "JE-BB132E1D", "  ");
        Assert.False(noCc.Succeeded);
        Assert.Equal("cc_required", noCc.Code);

        var noRef = await svc.RetagCostCenterAsync(owner, "JE-NOPE", "حافلة 481");
        Assert.False(noRef.Succeeded);
        Assert.Equal("not_found", noRef.Code);
    }
}
