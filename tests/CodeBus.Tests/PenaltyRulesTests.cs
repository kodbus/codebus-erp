using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٩ — قواعد الجزاءات: سماح التأخير، معامل يوم الغياب، وسقف إجمالي الخصم في كشف المرتبات.
/// الافتراضي (سماح ٠ · معامل ١ · بلا سقف) هو سلوك البرنامج اليوم، فلا يتغير شيء حتى تُضبط.
/// </summary>
public class PenaltyRulesTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, SettingsService Settings, PayrollSheetService Sheet, int EmpId)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 19, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PR", Name = "مكتب الجزاءات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var emp = new Employee { FullName = "موظف الجزاءات", Salary = 3000m, Allowances = 0m, IsActive = true, OfficeId = office.Id };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();
        // حضور 20 يومًا من أصل متوقع، وتأخير 60 دقيقة في أحد الأيام
        for (var i = 1; i <= 20; i++)
        {
            db.AttendanceRecords.Add(new AttendanceRecord
            {
                EmployeeId = emp.Id, OfficeId = office.Id, Date = $"2026-12-{i:00}",
                LateMinutes = i == 1 ? 60 : 0, Deduction = 0m, Source = "test", IsVoid = false
            });
        }
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPR", Role.Owner, "اختبار", office.Id);
        var settings = new SettingsService(db);
        return (fx, db, actor, settings, new PayrollSheetService(db, settings, fx.Clock), emp.Id);
    }

    [Fact(DisplayName = "الافتراضي: خصم الغياب يوم كامل والتأخير بلا سماح، وبعد ضبط القواعد يتغيّر الخصم")]
    public async Task Rules_Change_Deduction()
    {
        var (fx, db, actor, settings, sheet, empId) = await Setup();
        await using var _fx = fx; await using var _db = db;

        var before = await sheet.BuildAsync("2026-12", null);
        var row = before.Rows.Single(r => r.EmployeeId == empId);
        Assert.True(row.AbsenceDays > 0, "يجب أن يُحسب غياب لهذا الموظف");
        // الافتراضي: خصم الغياب = أيام × قيمة اليوم، وخصم التأخير = الدقائق × قيمة الدقيقة بلا سماح
        Assert.Equal(decimal.Round(row.AbsenceDays * PayrollSheetService.DayValue(3000m), 2), row.AbsenceDeduction);
        Assert.Equal(decimal.Round(row.LateMinutes * PayrollSheetService.MinuteValue(3000m), 2), row.LateDeduction);

        // سماح 60 دقيقة ومعامل غياب 0.5
        await settings.SetAsync(SettingsService.HrLateGraceMinutes, "60");
        await settings.SetAsync(SettingsService.HrAbsenceDayFactor, "0.5");
        var after = await sheet.BuildAsync("2026-12", null);
        var r2 = after.Rows.Single(r => r.EmployeeId == empId);
        Assert.Equal(0m, r2.LateDeduction);
        Assert.Equal(decimal.Round(r2.AbsenceDays * PayrollSheetService.DayValue(3000m) * 0.5m, 2), r2.AbsenceDeduction);

        // سقف 1٪ من الأساسي = 30 ج.م
        await settings.SetAsync(SettingsService.HrDeductionCapPercent, "1");
        var capped = await sheet.BuildAsync("2026-12", null);
        var r3 = capped.Rows.Single(r => r.EmployeeId == empId);
        Assert.True(r3.Deduction <= 30m, $"الخصم {r3.Deduction} يجب ألا يتجاوز السقف 30");
    }
}
