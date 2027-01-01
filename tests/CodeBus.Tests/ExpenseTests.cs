using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>المصروفات: كل مصروف حركة خزينة خارج واحدة بنفس المرجع، ولا مصروف بلا بيان أو بمبلغ غير موجب.</summary>
public class ExpenseTests
{
    [Fact(DisplayName = "المصروف: يُسجَّل كحركة خزينة خارج واحدة، ويُرفض الناقص، ويُحسب إجمالي البند")]
    public async Task Expense_RecordsTreasuryOut()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var expenses = new ExpenseService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var before = await treasury.BalanceAsync(office.Id);

        Assert.False((await expenses.AddAsync(actor, office.Id, "وقود", 0m, "سولار", null)).Succeeded);
        Assert.False((await expenses.AddAsync(actor, office.Id, "وقود", 500m, "  ", null)).Succeeded);
        Assert.False((await expenses.AddAsync(actor, null, "وقود", 500m, "سولار", null)).Succeeded);   // مكتب مطلوب للمالك

        var added = await expenses.AddAsync(actor, office.Id, "وقود", 500m, "سولار 40 لتر", null);
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal(500m, before - await treasury.BalanceAsync(office.Id));

        var movements = await db.TreasuryTransactions.Where(t => t.ReferenceNumber == added.Value!.ReferenceNumber).ToListAsync();
        Assert.Single(movements);
        Assert.Equal(LedgerDirection.Out, movements[0].Direction);
        Assert.Equal(500m, movements[0].Amount);

        Assert.True((await expenses.AddAsync(actor, office.Id, "صيانة", 250m, "تغيير زيت", null)).Succeeded);
        var byCategory = await expenses.ByCategoryAsync(office.Id);
        Assert.Equal(2, byCategory.Count);
        Assert.Equal(500m, byCategory.Single(x => x.Category == "وقود").Total);
        Assert.Equal(750m, byCategory.Sum(x => x.Total));
    }
}
