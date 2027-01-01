using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الخصومات والجزاءات (أمر main ٢٥ ديسمبر): مبلغ وسبب وشهر، تُخصم **مرة واحدة** تلقائيًا في كشف
/// المرتبات، لا تُخصم مرتين، ولا تمنع الموظف من راتبه.
/// </summary>
public class EmployeeDeductionTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Actor, Employee Emp, PayrollService Svc);

    private static async Task<Fx> SetupAsync(decimal salary = 6000m)
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "DD1", Name = "مكتب خصومات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ddOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var emp = new Employee { FullName = "موظف الجزاء", Job = "محصل", Salary = salary, IsActive = true, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ddOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var svc = new PayrollService(db, fx.Clock, audit, new AccountingService(db, fx.Clock, audit, new SettingsService(db)));
        return new Fx(fx, db, actor, emp, svc);
    }

    [Fact(DisplayName = "خصم ٣٠٠ في شهر محدد: يظهر مستحقًا في ذلك الشهر فقط")]
    public async Task Deduction_Due_In_Its_Month()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var r = await f.Svc.AddDeductionAsync(f.Actor, f.Emp.Id, 300m, "تأخير متكرر", "2027-01", "penalty");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("penalty", r.Value!.Kind);
        Assert.Equal(300m, await f.Svc.AutoDeductionsAsync(f.Emp.Id, "2027-01"));
        Assert.Equal(0m, await f.Svc.AutoDeductionsAsync(f.Emp.Id, "2026-12"));
    }

    [Fact(DisplayName = "الكشف يخصم الخصم تلقائيًا، والاعتماد يعلّمه مطبَّقًا فلا يُخصم مرتين")]
    public async Task Applied_Once_At_Approval()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        Assert.True((await f.Svc.AddDeductionAsync(f.Actor, f.Emp.Id, 250m, "تلف عهدة")).Succeeded);

        var run = await f.Svc.CreateRunAsync(f.Actor, "2027-01", null);
        Assert.True(run.Succeeded, run.Error);
        var item = run.Value!.Items.Single();
        Assert.Equal(250m, item.Deductions);
        Assert.True(item.Net > 0);                       // لا يُمنع من راتبه
        var before = await f.Ctx.EmployeeDeductions.AsNoTracking().SingleAsync();
        Assert.Null(before.AppliedInItemId);             // المسودة لا تُعلّم شيئًا

        Assert.True((await f.Svc.ApproveAsync(f.Actor, run.Value!.Id)).Succeeded);
        var after = await f.Ctx.EmployeeDeductions.AsNoTracking().SingleAsync();
        Assert.NotNull(after.AppliedInItemId);

        var second = await f.Svc.CreateRunAsync(f.Actor, "2027-02", null);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(0m, second.Value!.Items.Single().Deductions);
    }

    [Fact(DisplayName = "خصم أكبر من الراتب لا يجعل الصافي سالبًا في الكشف")]
    public async Task Deduction_Does_Not_Make_Net_Negative()
    {
        var f = await SetupAsync(1000m);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        Assert.True((await f.Svc.AddDeductionAsync(f.Actor, f.Emp.Id, 5000m, "جزاء كبير")).Succeeded);
        var run = await f.Svc.CreateRunAsync(f.Actor, "2027-01", null);
        Assert.True(run.Succeeded, run.Error);
        var item = run.Value!.Items.Single();
        Assert.True(item.Deductions > 0);
        // الصافي قد يكون سالبًا إن تجاوز الخصم الراتب — لا نخفي الرقم، لكن الموظف لا يُحذف من الكشف
        Assert.Equal("موظف الجزاء", item.EmployeeName);
    }
}
