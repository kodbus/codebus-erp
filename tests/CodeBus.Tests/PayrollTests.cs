using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>المرتبات: الصافي = راتب − خصومات حضور − سلف، والاعتماد يُرحّل حركة خزينة وقيدًا لكل موظف مرة واحدة.</summary>
public class PayrollTests
{
    [Fact(DisplayName = "المرتبات: الصافي محسوب من الحضور والسلف، والاعتماد يُرحّل حركة خزينة وقيدًا ولا يتكرر")]
    public async Task Payroll_ComputesNetAndPostsOnce()
    {
        // 20 ديسمبر 2026، 12:00 UTC = 14:00 القاهرة
        await using var fx = new TestDb(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var settings = new SettingsService(db);
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, settings);
        var treasury = new TreasuryService(db, fx.Clock, audit, accounting);
        var collections = new CollectionService(db, fx.Clock, audit, accounting);
        var attendance = new AttendanceService(db, fx.Clock, audit);
        var payroll = new PayrollService(db, fx.Clock, audit, accounting);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var emp = await collections.AddEmployeeAsync(actor, "احمد محمد نوح", "موظف حجز", office.Id, 3600m, null, "4066");
        Assert.True(emp.Succeeded, emp.Error);
        var id = emp.Value!.Id;

        // حضور اليوم: تأخير 300 وانصراف 14:00 ونهاية الوردية 01:00 → خصم 75 (0.25 للدقيقة)
        Assert.True((await attendance.CheckInAsync(actor, id)).Succeeded);
        Assert.True((await attendance.CheckOutAsync(actor, id)).Succeeded);
        // سلفة 200
        Assert.True((await payroll.AddAdvanceAsync(actor, id, 200m, "سلفة")).Succeeded);

        var run = await payroll.CreateRunAsync(actor, "2026-12", office.Id);
        Assert.True(run.Succeeded, run.Error);
        var item = run.Value!.Items.Single();
        Assert.Equal(3600m, item.BaseSalary);
        // القاعدة الجديدة: خصم التأخير ٧٥ + خصم غياب (١٦ يومًا من ١٧ متوقعة حتى ٢٠ ديسمبر × ١٢٠ قيمة اليوم)
        Assert.Equal(1995m, item.Deductions);
        Assert.Equal(200m, item.Advances);
        Assert.Equal(1405m, item.Net);

        // لا اعتماد متكرر لنفس الشهر
        Assert.False((await payroll.CreateRunAsync(actor, "2026-12", office.Id)).Succeeded);

        var before = await treasury.BalanceAsync(office.Id);
        var approved = await payroll.ApproveAsync(actor, run.Value!.Id);
        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal(1405m, approved.Value);
        Assert.Equal(1405m, before - await treasury.BalanceAsync(office.Id));

        var posted = await db.PayrollItems.AsNoTracking().SingleAsync(i => i.RunId == run.Value.Id);
        Assert.NotNull(posted.TreasuryTransactionId);
        Assert.NotNull(posted.JournalEntryId);

        // القيد متوازن ويخصم من حساب النقدية
        var tb = await accounting.TrialBalanceAsync();
        Assert.True(tb.Balanced);
        Assert.Equal(1405m, tb.Rows.Single(r => r.Code == "5050").Balance);   // مصروف مدين
        Assert.Equal(-1405m, tb.Rows.Single(r => r.Code == AccountingService.OfficeCashCode(office.Id)).Balance); // خزينة مكتب الموظف

        // تشغيل معتمد لا يُحذف، والمسودة تُحذف
        Assert.False((await payroll.DeleteDraftAsync(actor, run.Value.Id)).Succeeded);
        var draft = await payroll.CreateRunAsync(actor, "2026-11", office.Id);
        Assert.True(draft.Succeeded, draft.Error);
        Assert.True((await payroll.DeleteDraftAsync(actor, draft.Value!.Id)).Succeeded);
        Assert.DoesNotContain(await payroll.RunsAsync(), r => r.Period == "2026-11");

        // السلفة صارت مخصومة، والاعتماد الثاني مرفوض
        Assert.Empty(await payroll.OpenAdvancesAsync());
        Assert.False((await payroll.ApproveAsync(actor, run.Value.Id)).Succeeded);
    }
}
