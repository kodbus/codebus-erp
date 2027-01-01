using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٥٧: تسوية نهاية الخدمة — الحساب، المسودة، الاعتماد والصرف بقيد على 5050.</summary>
public class EndOfServiceTests
{
    [Fact(DisplayName = "نهاية الخدمة: تُحسب الإجازات والمكافأة، وتُصرف مرة واحدة باعتماد، وتُرحَّل على 5050")]
    public async Task EndOfService_Compute_Approve()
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
        var settings = new SettingsService(db);
        var accounting = new AccountingService(db, fx.Clock, audit, settings);
        var eos = new EndOfServiceService(db, fx.Clock, audit, accounting);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var empId = db.Employees.Select(e => e.Id).First();

        var hire = new DateTime(2020, 1, 1);
        var last = new DateTime(2025, 1, 1);     // ٥ سنوات خدمة
        var r = await eos.SaveDraftAsync(actor, 0, empId, "2020-01-01", "2025-01-01", "استقالة",
            leaveDays: 10m, gratuityDaysPerYear: 30m, gratuityOverride: null, otherDues: 0m, deductions: 500m, note: null);
        Assert.True(r.Succeeded, r.Error);
        var s = r.Value!;
        Assert.Equal(6000m / 30m, s.DailySalary);          // 200 أجر اليوم
        Assert.Equal(2000m, s.LeavePay);                    // 10 × 200
        Assert.Equal(5.00m, s.YearsOfService);              // ١٨٢٧ يومًا ÷ ٣٦٥٫٢٥ ≈ ٥ سنوات
        Assert.Equal(30000m, s.GratuityAmount);             // ٥ × ٣٠ × ٢٠٠
        Assert.Equal(31500m, s.NetDues);                    // ٢٠٠٠ + ٣٠٠٠٠ − ٥٠٠
        Assert.Equal("مسودة", s.Status);
        Assert.Equal(hire, db.Employees.Single().HireDate);  // تاريخ التعيين يُثبت على الملف

        Assert.False((await eos.SaveDraftAsync(actor, 0, empId, "2025-01-01", "2024-01-01", "استقالة", 0, 0, null, 0, 0, null)).Succeeded);
        Assert.False((await eos.SaveDraftAsync(actor, 0, empId, "2020-01-01", "2025-01-01", "استقالة", 0, 0, null, 0, 999999, null)).Succeeded);

        var net = s.NetDues;
        var approved = await eos.ApproveAsync(actor, s.Id, stopEmployee: true);
        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal(net, approved.Value);

        var mv = db.TreasuryTransactions.Single(t => t.Category == "أجور نهاية خدمة");
        Assert.Equal(LedgerDirection.Out, mv.Direction);
        Assert.Equal(net, mv.Amount);
        Assert.Equal(office.Id, mv.OfficeId);
        var je = db.JournalEntries.Single(j => j.SourceType == TreasuryPostingService.SourceType && j.SourceId == mv.Id.ToString());
        Assert.Contains(je.Lines, l => l.AccountCode == "5050" && l.Debit == net);
        Assert.False(db.Employees.Single().IsActive);          // أُوقف الموظف بطلب المالك

        Assert.False((await eos.ApproveAsync(actor, s.Id, false)).Succeeded);   // لا صرف مرتين
        Assert.Equal(last, s.LastWorkingDate);
        Assert.Equal(now.Year, s.CreatedAtUtc.Year);
    }
}
