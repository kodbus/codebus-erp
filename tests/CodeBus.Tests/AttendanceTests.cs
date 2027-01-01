using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الحضور: مرة واحدة في اليوم، والتأخير والانصراف المبكر يُحسبان، والخصم من الراتب، وكشف الحساب يجمعها.</summary>
public class AttendanceTests
{
    [Fact(DisplayName = "الحضور: تسجيل واحد في اليوم، والخصم يُحسب من دقائق التأخير والانصراف، وكشف الحساب يجمع التحصيل")]
    public async Task Attendance_ComputesLateEarlyAndDeduction()
    {
        // الساعة 12:00 UTC = 14:00 بتوقيت القاهرة؛ الدوام 09:00 - 17:00
        await using var fx = new TestDb(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var collections = new CollectionService(db, fx.Clock, audit);
        var attendance = new AttendanceService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var emp = await collections.AddEmployeeAsync(actor, "احمد محمد نوح", "موظف حجز", office.Id, 3600m, null, "4066");
        Assert.True(emp.Succeeded, emp.Error);
        var id = emp.Value!.Id;

        var first = await attendance.CheckInAsync(actor, id);
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(300, first.Value!.LateMinutes);            // 14:00 - 09:00

        var again = await attendance.CheckInAsync(actor, id);
        Assert.False(again.Succeeded);                           // مرة واحدة في اليوم

        var checkOut = await attendance.CheckOutAsync(actor, id);
        Assert.True(checkOut.Succeeded, checkOut.Error);
        // نهاية الوردية الافتراضية 01:00 ص كما في القديمة (attCfg.end = 0100)، فانصراف 14:00 ليس مبكرًا
        Assert.Equal(0, checkOut.Value!.EarlyMinutes);
        Assert.Equal(75m, checkOut.Value!.Deduction);             // 300 × (3600 / 30 / 8 / 60)

        Assert.False((await attendance.CheckOutAsync(actor, id)).Succeeded);  // انصراف مرة واحدة

        // كارت QR ثابت للموظف، ويُقرأ به الموظف نفسه
        var token = await attendance.QrTokenAsync(id);
        Assert.Equal(token, await attendance.QrTokenAsync(id));
        Assert.Equal(id, (await attendance.FindByQrAsync(token))!.Id);
        Assert.Null(await attendance.FindByQrAsync("غير-موجود"));

        Assert.True((await collections.CollectAsync(actor, id, 370m, "نقدي", null)).Succeeded);

        var statement = await attendance.StatementAsync(id, "2026-12-01", "2026-12-31");
        Assert.Equal(1, statement.DaysPresent);
        Assert.Equal(300, statement.LateMinutes);
        Assert.Equal(75m, statement.Deductions);
        Assert.Equal(3600m, statement.Salary);
        Assert.Equal(370m, statement.CollectionsTotal);
        Assert.Equal(3525m, statement.Net);

        // الإلغاء يحتاج سببًا، وبعد الإلغاء يمكن تسجيل حضور جديد
        var recordId = first.Value!.Id;
        Assert.False((await attendance.VoidAsync(actor, recordId, "")).Succeeded);
        Assert.True((await attendance.VoidAsync(actor, recordId, "خطأ في الجهاز")).Succeeded);
        Assert.True((await attendance.CheckInAsync(actor, id)).Succeeded);
    }
}
