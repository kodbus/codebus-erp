using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>خانات المبالغ الثلاث (نقدي · محفظة · إنستاباي) في نوافذ استلام المال — طلب المالك ٢٤ ديسمبر.</summary>
public class SplitMoneyTests
{
    [Fact(DisplayName = "حركة خزينة بثلاث خانات: صف لكل طريقة، والإجمالي مجموعها، والسالب مرفوض")]
    public async Task Manual_Entry_Three_Boxes_Posts_One_Row_Per_Method()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        Assert.Equal("invalid_amount",
            (await treasury.AddManualEntryAsync(actor, LedgerDirection.In, -5m, 10m, 0m, "تحصيل", "سالب", office.Id)).Code);

        var ok = await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 120m, 80m, 50m, "تحصيل", "تحصيل مختلط", office.Id);
        Assert.True(ok.Succeeded, ok.Error);

        var rows = await db.TreasuryTransactions.Where(t => t.Category == "تحصيل").ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(LedgerDirection.In, r.Direction));
        Assert.Equal(120m, rows.Single(r => r.Method == "cash").Amount);
        Assert.Equal(80m, rows.Single(r => r.Method == "wallet").Amount);
        Assert.Equal(50m, rows.Single(r => r.Method == "insta").Amount);
        Assert.Equal(250m, rows.Sum(r => r.Amount));

        var summary = await treasury.SummaryAsync(office.Id);
        Assert.Equal(250m, summary.TotalIn);
    }
}
