using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// جدول المرتبات كما في القديمة: الأساسي · البدلات · غياب (يوم) · تأخير (د) · خصم · تأمينات · سلف · الصافي،
/// وأن «تشغيل مرتبات شهر» يأخذ أرقامه من هذا الجدول لا من رقم مجمّع.
/// </summary>
public class PayrollSheetTests
{
    [Fact(DisplayName = "جدول المرتبات: الغياب والتأخير والخصم والتأمينات والسلف والصافي، والتشغيل يتبع الجدول")]
    public async Task Sheet_Computes_All_Columns_And_Feeds_Payroll_Run()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "PS", Name = "مكتب المرتبات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPS", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var collections = new CollectionService(db, fx.Clock, audit);

        var emp = (await collections.AddEmployeeAsync(actor, "موظف الجدول", "محاسب", office.Id, 6000m, "01000000888", null, null, 500m)).Value!;

        var settings = new SettingsService(db);
        await settings.SetAsync(SettingsService.PayrollInsurancePercent, "11", default);
        await settings.SetAsync(SettingsService.PayrollWorkDays, "26", default);

        // ٣ أيام حضور في ديسمبر: تأخير ٢٠ + انصراف مبكر ١٠ = ٣٠ دقيقة
        db.AttendanceRecords.AddRange(
            new AttendanceRecord { EmployeeId = emp.Id, OfficeId = office.Id, Date = "2026-12-01", LateMinutes = 20, EarlyMinutes = 10, IsVoid = false },
            new AttendanceRecord { EmployeeId = emp.Id, OfficeId = office.Id, Date = "2026-12-02", LateMinutes = 0, EarlyMinutes = 0, IsVoid = false },
            new AttendanceRecord { EmployeeId = emp.Id, OfficeId = office.Id, Date = "2026-12-03", LateMinutes = 0, EarlyMinutes = 0, IsVoid = false });
        db.EmployeeAdvances.Add(new EmployeeAdvance { EmployeeId = emp.Id, Amount = 400m, GivenAtUtc = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc), CreatedByUserId = owner.Id });
        await db.SaveChangesAsync();

        // ساعة الاختبار المثبَّتة: بدونها يعتمد «الأيام المتوقعة» على تاريخ اليوم الحقيقي ويسقط بعد تغيّر التاريخ.
        var sheetSvc = new PayrollSheetService(db, settings, fx.Clock);
        var sheet = await sheetSvc.BuildAsync("2026-12", office.Id);
        var row = Assert.Single(sheet.Rows);

        Assert.Equal(6000m, row.Basic);
        Assert.Equal(500m, row.Allowances);
        Assert.Equal(18, row.AbsenceDays);          // ٢١ متوقعة حتى ٢٥ ديسمبر − ٣ حضور
        Assert.Equal(30, row.LateMinutes);          // تأخير + انصراف مبكر
        Assert.Equal(3600m, row.AbsenceDeduction);  // ١٨ × (٦٠٠٠÷٣٠)
        Assert.Equal(12.50m, row.LateDeduction);     // ٣٠ × (٦٠٠٠÷(٣٠×٨×٦٠)) = ٣٠ × ٠٫٤١٦٧
        Assert.Equal(3612.50m, row.Deduction);
        Assert.Equal(660m, row.Insurance);          // ١١٪ من ٦٠٠٠
        Assert.Equal(400m, row.Advances);
        Assert.Equal(1827.50m, row.Net);            // ٦٠٠٠ + ٥٠٠ − ٣٦١٢٫٥٠ − ٦٦٠ − ٤٠٠

        // «تشغيل مرتبات شهر» يأخذ أرقامه من الجدول
        var payroll = new PayrollService(db, fx.Clock, audit, new AccountingService(db, fx.Clock, audit, settings));
        var run = await payroll.CreateRunAsync(actor, "2026-12", office.Id);
        Assert.True(run.Succeeded, run.Error);
        var item = await db.PayrollItems.FirstAsync(i => i.RunId == run.Value!.Id);
        Assert.Equal(6000m, item.BaseSalary);
        Assert.Equal(500m, item.Allowances);
        Assert.Equal(18, item.AbsenceDays);
        Assert.Equal(30, item.LateMinutes);
        Assert.Equal(3612.50m, item.Deductions);
        Assert.Equal(660m, item.Insurance);
        Assert.Equal(400m, item.Advances);
        Assert.Equal(1827.50m, item.Net);
    }
}
