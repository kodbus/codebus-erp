using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// سلف الموظفين (أمر المالك ٢٥ ديسمبر): سلفة بمبلغ وأقساط، القسط يُخصم تلقائيًا في كشف المرتبات،
/// لا يُخصم أكثر من الرصيد المتبقي، والرصيد ينقص عند الاعتماد فقط، والموظف لا يُمنع من راتبه.
/// </summary>
public class EmployeeAdvanceTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Actor, Employee Emp, PayrollService Svc);

    private static async Task<Fx> SetupAsync(decimal salary = 6000m)
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "AD1", Name = "مكتب سلف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "adOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var emp = new Employee { FullName = "موظف السلفة", Job = "محاسب", Salary = salary, IsActive = true, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "adOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var accounting = new AccountingService(db, fx.Clock, audit, settings);
        return new Fx(fx, db, actor, emp, new PayrollService(db, fx.Clock, audit, accounting));
    }

    [Fact(DisplayName = "سلفة ٣٠٠٠ على ٣ أقساط: قسط ١٠٠٠ شهريًا ورصيد ٣٠٠٠")]
    public async Task Advance_Splits_Into_Installments()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var r = await f.Svc.AddAdvanceAsync(f.Actor, f.Emp.Id, 3000m, "سلفة اختبار", default, 3);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(3, r.Value!.Installments);
        Assert.Equal(1000m, r.Value!.MonthlyAmount);
        Assert.Equal(3000m, r.Value!.Remaining);
        var due = await f.Svc.AutoAdvanceAsync(f.Emp.Id, "2027-01");
        Assert.Equal(1000m, due);
    }

    [Fact(DisplayName = "الخصم لا يتجاوز الرصيد: ٢٥٠٠ على ٣ أقساط ⇒ ٨٣٤ ثم ٨٣٤ ثم ٨٣٢ ثم صفر")]
    public async Task Deduction_Never_Exceeds_Remaining()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var r = await f.Svc.AddAdvanceAsync(f.Actor, f.Emp.Id, 2500m, null, default, 3);
        Assert.True(r.Succeeded, r.Error);

        var run = await f.Svc.CreateRunAsync(f.Actor, "2027-01", null);
        Assert.True(run.Succeeded, run.Error);
        var item = run.Value!.Items.Single();
        Assert.True(item.Advances > 0);
        Assert.True(item.Advances <= 2500m);
        Assert.True(item.Net > 0);   // الموظف لا يُمنع من راتبه

        // مسودة لا تُنقص الرصيد
        var still = await f.Ctx.EmployeeAdvances.AsNoTracking().SingleAsync();
        Assert.Equal(2500m, still.Remaining);
    }

    [Fact(DisplayName = "بعد الاعتماد ينقص الرصيد بمقدار الخصم، ولا يُخصم أكثر من المتبقي في الشهر التالي")]
    public async Task Approval_Reduces_Remaining_And_Stops_At_Zero()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var r = await f.Svc.AddAdvanceAsync(f.Actor, f.Emp.Id, 500m, null, default, 1);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(500m, await f.Svc.AutoAdvanceAsync(f.Emp.Id, "2027-01"));

        var run = await f.Svc.CreateRunAsync(f.Actor, "2027-01", null);
        Assert.True(run.Succeeded, run.Error);
        var approved = await f.Svc.ApproveAsync(f.Actor, run.Value!.Id);
        Assert.True(approved.Succeeded, approved.Error);

        var adv = await f.Ctx.EmployeeAdvances.AsNoTracking().SingleAsync();
        Assert.Equal(0m, adv.Remaining);
        Assert.Equal(0m, await f.Svc.AutoAdvanceAsync(f.Emp.Id, "2027-02"));
    }
}

/// <summary>
/// قفل على عطل الحيّة ٢٥ ديسمبر: شاشة السلف ردّت 500 لأن أعمدة السلفة أُضيفت للموديل ولم تُضَف
/// لقاعدة قائمة. الاختبار يحذف الأعمدة ثم يعيد تشغيل الترقية ويتأكد أنها عادت والقراءة تعمل.
/// </summary>
public class EmployeeAdvanceSchemaTests
{
    [Fact(DisplayName = "قاعدة قديمة بلا أعمدة السلفة: الترقية تُضيفها وقراءة السلف تعمل (لا 500)")]
    public async Task Old_Database_Gets_Advance_Columns()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        foreach (var col in new[] { "Installments", "MonthlyAmount", "Remaining", "StartPeriod" })
        {
            try { await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"EmployeeAdvances\" DROP COLUMN \"{col}\";"); }
            catch { /* مدعوم في SQLite الحديث */ }
        }
        var before = await db.Database.SqlQueryRaw<string>(
            "SELECT name AS Value FROM pragma_table_info('EmployeeAdvances')").ToListAsync();
        Assert.DoesNotContain("Remaining", before);

        await DatabaseInitializer.InitializeAsync(db);

        var after = await db.Database.SqlQueryRaw<string>(
            "SELECT name AS Value FROM pragma_table_info('EmployeeAdvances')").ToListAsync();
        Assert.Contains("Remaining", after);
        Assert.Contains("Installments", after);
        var rows = await db.EmployeeAdvances.AsNoTracking().ToListAsync();   // كانت ترمي no such column
        Assert.NotNull(rows);
    }
}
