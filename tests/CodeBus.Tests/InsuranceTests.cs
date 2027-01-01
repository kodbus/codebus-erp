using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>التأمينات الاجتماعية: نسبة الموظف ونسبة الشركة من الإعدادات، والترحيل على حساب التأمينات المستحقة 2020.</summary>
public class InsuranceTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Owner)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var user = new AppUser { UserName = "insOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return (fx, db, new Actor(user.Id, "insOwner", Role.Owner, "اختبار"));
    }

    [Fact]
    public void Account_2020_exists_in_seed_as_liability()
    {
        var row = AccountService.Seed.FirstOrDefault(a => a.Code == "2020");
        Assert.Equal("2020", row.Code);
        Assert.Equal("liab", row.Type);
        Assert.Equal("cr", row.Nature);
    }

    [Fact(DisplayName = "حساب التأمينات 2020 يُضاف عند أول ترحيل تأمينات مرة واحدة فقط")]
    public async Task EnsureInsuranceAccount_adds_2020_once()
    {
        var (fx, db, owner) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var svc = new PayrollService(db, fx.Clock, new AuditService(db, fx.Clock),
            new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), new SettingsService(db)));
        Assert.False(await db.Accounts.AnyAsync(a => a.Code == "2020"));
        await svc.EnsureInsuranceAccountAsync(default);
        await svc.EnsureInsuranceAccountAsync(default);
        var one = Assert.Single(await db.Accounts.Where(a => a.Code == "2020").ToListAsync());
        Assert.Equal("liab", one.Type);
        Assert.Equal("cr", one.Nature);
    }

    [Fact]
    public async Task CreateRun_computes_employee_and_company_shares_from_settings()
    {
        var (fx, db, owner) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var clock = fx.Clock;
        var settings = new SettingsService(db);
        await settings.SetAsync(SettingsService.PayrollInsurancePercent, "11", default);
        await settings.SetAsync(SettingsService.PayrollInsuranceCompanyPercent, "18.75", default);
        db.Employees.Add(new Employee { FullName = "موظف تأمينات", Salary = 4000m, IsActive = true });
        await db.SaveChangesAsync();
        var svc = new PayrollService(db, clock, new AuditService(db, clock), new AccountingService(db, clock, new AuditService(db, clock), new SettingsService(db)));
        var run = await svc.CreateRunAsync(owner, "2026-12", null, default);
        Assert.True(run.Succeeded, run.Error);
        var item = await db.PayrollItems.FirstAsync(i => i.RunId == run.Value!.Id);
        Assert.Equal(440m, item.Insurance);
        Assert.Equal(750m, item.CompanyInsurance);
        Assert.Equal(3560m, item.Net);
    }

    [Fact]
    public async Task InsuranceStatement_lists_employee_with_both_shares()
    {
        var (fx, db, owner) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var clock = fx.Clock;
        var settings = new SettingsService(db);
        await settings.SetAsync(SettingsService.PayrollInsurancePercent, "10", default);
        await settings.SetAsync(SettingsService.PayrollInsuranceCompanyPercent, "20", default);
        db.Employees.Add(new Employee { FullName = "سالم", Salary = 3000m, IsActive = true });
        await db.SaveChangesAsync();
        var svc = new PayrollService(db, clock, new AuditService(db, clock), new AccountingService(db, clock, new AuditService(db, clock), new SettingsService(db)));
        var run = await svc.CreateRunAsync(owner, "2026-12", null, default);
        Assert.True(run.Succeeded, run.Error);
        var rows = await svc.InsuranceStatementAsync("2026-12", null, default);
        var row = Assert.Single(rows);
        Assert.Equal(300m, row.EmployeeShare);
        Assert.Equal(600m, row.CompanyShare);
    }
}
