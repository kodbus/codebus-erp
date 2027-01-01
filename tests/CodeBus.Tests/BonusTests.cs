using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٥٨: مكافأة تُعتمد نقدًا (حركة خزينة + قيد 5050)، وأخرى تُصرف مع المرتب فتدخل الصافي.</summary>
public class BonusTests
{
    [Fact(DisplayName = "المكافآت: النقدية تُصرف بقيد 5050، والمكافأة مع المرتب تدخل صافي الجدول ثم تُعلَّم مصروفة")]
    public async Task Bonus_Cash_And_WithPayroll()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Employees.Add(new Employee { FullName = "محمد سعد", Job = "كاشير", Salary = 6000m, IsActive = true, OfficeId = office.Id, CreatedAtUtc = now });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var bonuses = new BonusService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var empId = db.Employees.Select(e => e.Id).First();
        var period = PayrollService.CurrentPeriod();

        // ١) مكافأة نقدًا
        var cash = await bonuses.SaveDraftAsync(actor, 0, empId, "حافز", 500m, "أداء الشهر", period, withPayroll: false);
        Assert.True(cash.Succeeded, cash.Error);
        Assert.Equal("مسودة", cash.Value!.Status);
        Assert.True((await bonuses.ApproveAsync(actor, cash.Value.Id)).Succeeded);
        var mv = db.TreasuryTransactions.Single(t => t.Category == "أجور ومكافآت");
        Assert.Equal(500m, mv.Amount);
        Assert.Equal(LedgerDirection.Out, mv.Direction);
        Assert.Contains(db.JournalEntries.Where(j => j.SourceType == TreasuryPostingService.SourceType && j.SourceId == mv.Id.ToString()),
            j => j.Lines.Any(l => l.AccountCode == "5050" && l.Debit == 500m));
        Assert.False((await bonuses.ApproveAsync(actor, cash.Value.Id)).Succeeded);   // لا صرف مرتين

        // ٢) مكافأة مع المرتب: لا حركة خزينة، وتظهر في صافي الجدول
        var withPay = await bonuses.SaveDraftAsync(actor, 0, empId, "مكافأة عيد", 1000m, null, period, withPayroll: true);
        Assert.True(withPay.Succeeded, withPay.Error);
        Assert.True((await bonuses.ApproveAsync(actor, withPay.Value!.Id)).Succeeded);
        Assert.Equal(1, db.TreasuryTransactions.Count(t => t.Category == "أجور ومكافآت"));   // لم تُصرف نقدًا
        Assert.Equal(1000m, await bonuses.PendingForMonthAsync(empId, period));

        var sheet = await new PayrollSheetService(db, new SettingsService(db), fx.Clock).BuildAsync(period, null);
        var row = sheet.Rows.Single();
        Assert.Equal(1000m, row.Bonuses);
        Assert.Equal(decimal.Round(row.Basic + row.Allowances + row.Commission + row.Bonuses - row.Deduction - row.Insurance - row.Advances, 2), row.Net);
        Assert.True(row.Net > row.Basic);      // المكافأة رفعت الصافي

        Assert.False((await bonuses.SaveDraftAsync(actor, 0, empId, "حافز", 0m, null, period, true)).Succeeded);   // صفر مرفوض
        Assert.False((await bonuses.SaveDraftAsync(actor, 0, empId, "حافز", 100m, null, "2026-13", true)).Succeeded); // شهر غلط
    }
}
