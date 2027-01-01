using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الإلغاء بقيد عكسي: لا حذف ولا تعديل لمبلغ. الإلغاء يسجّل حركة معاكسة بسبب مكتوب،
/// ويُرفض مرتين، ويُرفض بلا سبب، ويُرفض من غير المالك والمحاسب، ويعكس تحويل الخزينتين بكلا طرفيه.
/// </summary>
public class TreasuryReversalTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, TreasuryService Treasury, Actor Owner, int OfficeId, int Office2Id)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var o1 = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = o1.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new TreasuryService(db, fx.Clock, audit), new Actor(owner.Id, "owner", Role.Owner, "اختبار"), o1.Id, o2.Id);
    }

    [Fact(DisplayName = "قيد عكسي: يعيد رصيد الخزينة، ويرفض التكرار وبلا سبب ومن غير المالك")]
    public async Task Reversal_RestoresBalance_AndRefusesRepeat()
    {
        var (fx, db, treasury, owner, officeId, _) = await SetupAsync();
        await using var _fx = fx;

        var before = await treasury.BalanceAsync(officeId);
        var entry = await treasury.AddManualEntryAsync(owner, LedgerDirection.Out, 250m, "وقود", "سولار 20 لتر", officeId);
        Assert.True(entry.Succeeded, entry.Error);
        Assert.Equal(before - 250m, await treasury.BalanceAsync(officeId));

        Assert.False((await treasury.ReverseAsync(owner, entry.Value!.Id, "  ")).Succeeded);
        var clerk = await db.Users.FirstAsync(u => u.UserName == "clerk");
        var clerkResult = await treasury.ReverseAsync(new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار"), entry.Value!.Id, "خطأ في المبلغ");
        Assert.False(clerkResult.Succeeded);
        Assert.Equal("forbidden", clerkResult.Code);

        var reversed = await treasury.ReverseAsync(owner, entry.Value!.Id, "خطأ في المبلغ");
        Assert.True(reversed.Succeeded, reversed.Error);
        Assert.Equal(1, reversed.Value);
        Assert.Equal(before, await treasury.BalanceAsync(officeId));

        var original = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.Id == entry.Value!.Id);
        Assert.NotNull(original.ReversedAtUtc);
        Assert.Equal("خطأ في المبلغ", original.ReversalReason);
        Assert.Equal(250m, original.Amount);

        var reversal = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.ReversalOfTransactionId == original.Id);
        Assert.Equal(LedgerDirection.In, reversal.Direction);
        Assert.Equal(250m, reversal.Amount);
        Assert.Equal(original.OfficeId, reversal.OfficeId);
        Assert.StartsWith("REV-", reversal.ReferenceNumber);

        var again = await treasury.ReverseAsync(owner, original.Id, "محاولة ثانية");
        Assert.False(again.Succeeded);
        Assert.Equal("already_reversed", again.Code);
        var reversalOfReversal = await treasury.ReverseAsync(owner, reversal.Id, "عكس العكسي");
        Assert.False(reversalOfReversal.Succeeded);
        Assert.Equal("is_reversal", reversalOfReversal.Code);
    }

    [Fact(DisplayName = "قيد عكسي: تحويل الخزينتين يُعكس بكلا طرفيه فيبقى الإجمالي كما كان")]
    public async Task Reversal_OfTransfer_ReversesBothLegs()
    {
        var (fx, db, treasury, owner, officeId, office2Id) = await SetupAsync();
        await using var _fx = fx;

        var totalBefore = await treasury.BalanceAsync(null);
        Assert.True((await treasury.TransferAsync(owner, officeId, office2Id, 400m, "دعم خزينة")).Succeeded);
        Assert.Equal(totalBefore, await treasury.BalanceAsync(null));
        Assert.Equal(-400m, await treasury.BalanceAsync(officeId));

        var outLeg = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.OfficeId == officeId && t.Direction == LedgerDirection.Out);
        var result = await treasury.ReverseAsync(owner, outLeg.Id, "تحويل بالخطأ");
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(2, result.Value);

        Assert.Equal(0m, await treasury.BalanceAsync(officeId));
        Assert.Equal(0m, await treasury.BalanceAsync(office2Id));
        Assert.Equal(totalBefore, await treasury.BalanceAsync(null));
    }

    [Fact(DisplayName = "قيد عكسي: إلغاء المصروف يعيد الخزينة ويخرجه من إجماليات البند")]
    public async Task Reversal_OfExpense_RestoresTreasuryAndTotals()
    {
        var (fx, db, treasury, owner, officeId, _) = await SetupAsync();
        await using var _fx = fx;

        var audit = new AuditService(db, fx.Clock);
        var expenses = new ExpenseService(db, fx.Clock, audit);
        var before = await treasury.BalanceAsync(officeId);

        var added = await expenses.AddAsync(owner, officeId, "صيانة", 300m, "تغيير إطارات", null);
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal(before - 300m, await treasury.BalanceAsync(officeId));
        Assert.Equal(300m, (await expenses.ByCategoryAsync(officeId)).Sum(x => x.Total));

        Assert.False((await expenses.ReverseAsync(owner, added.Value!.Id, "")).Succeeded);
        Assert.True((await expenses.ReverseAsync(owner, added.Value!.Id, "مصروف مكرر")).Succeeded);

        Assert.Equal(before, await treasury.BalanceAsync(officeId));
        Assert.DoesNotContain(await expenses.ByCategoryAsync(officeId), x => x.Category == "صيانة");

        var stored = await db.Expenses.AsNoTracking().FirstAsync(e => e.Id == added.Value!.Id);
        Assert.NotNull(stored.ReversedAtUtc);
        Assert.Equal("مصروف مكرر", stored.ReversalReason);
        Assert.Equal(300m, stored.Amount);

        Assert.False((await expenses.ReverseAsync(owner, stored.Id, "مرة أخرى")).Succeeded);
    }
}
