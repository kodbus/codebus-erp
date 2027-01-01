using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٤٨ — جدول الورديات والإجازات: حفظ خلية وردية، وطلب إجازة يُعتمد أو يُرفض بلا حذف، ومنع التداخل.
/// </summary>
public class ShiftPlanTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, ShiftPlanService Svc, int EmpId)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 18, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SH", Name = "مكتب الورديات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerSH", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        var emp = new Employee { FullName = "موظف الورديات", IsActive = true, OfficeId = office.Id };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerSH", Role.Owner, "اختبار", office.Id);
        return (fx, db, actor, new ShiftPlanService(db, fx.Clock, new AuditService(db, fx.Clock), new SettingsService(db)), emp.Id);
    }

    [Fact(DisplayName = "وردية: حفظ خلية وتحديثها، وإجازة تُعتمد مرة واحدة، ومنع التداخل")]
    public async Task Shift_And_Leave_Rules()
    {
        var (fx, db, actor, svc, empId) = await Setup();
        await using var _fx = fx; await using var _db = db;

        // حفظ وردية ثم تحديثها (لا خلايا مكررة)
        Assert.True((await svc.SaveCellAsync(actor, empId, "2026-12-28", "morning", null)).Succeeded);
        var updated = await svc.SaveCellAsync(actor, empId, "2026-12-28", "night", "تبديل");
        Assert.True(updated.Succeeded, updated.Error);
        Assert.Equal("night", updated.Value!.ShiftType);
        var week = await svc.WeekAsync("2026-12-28");
        Assert.Single(week);

        // تاريخ خاطئ أو موظف غير موجود
        Assert.False((await svc.SaveCellAsync(actor, empId, "28/12/2026", "morning", null)).Succeeded);
        Assert.False((await svc.SaveCellAsync(actor, 9999, "2026-12-28", "morning", null)).Succeeded);

        // إجازة: طلب ثم اعتماد، والبتّ مرة واحدة
        var req = await svc.RequestLeaveAsync(actor, empId, "2027-01-05", "2027-01-08", "annual", "سفر");
        Assert.True(req.Succeeded, req.Error);
        Assert.Equal("pending", req.Value!.Status);
        var approved = await svc.DecideLeaveAsync(actor, req.Value.Id, true);
        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal("approved", approved.Value!.Status);
        Assert.False((await svc.DecideLeaveAsync(actor, req.Value.Id, false)).Succeeded);

        // تداخل مع المعتمدة مرفوض
        var overlap = await svc.RequestLeaveAsync(actor, empId, "2027-01-07", "2027-01-10", "sick", null);
        Assert.False(overlap.Succeeded);
        Assert.Equal("overlap", overlap.Code);

        // فترة غير صحيحة مرفوضة
        Assert.False((await svc.RequestLeaveAsync(actor, empId, "2027-02-10", "2027-02-01", "annual", null)).Succeeded);
        Assert.False((await svc.RequestLeaveAsync(actor, empId, "", "", "annual", null)).Succeeded);

        // الطلب يبقى في السجل بعد الرفض
        var req2 = await svc.RequestLeaveAsync(actor, empId, "2027-03-01", "2027-03-02", "unpaid", null);
        Assert.True(req2.Succeeded, req2.Error);
        Assert.True((await svc.DecideLeaveAsync(actor, req2.Value!.Id, false)).Succeeded);
        var all = await svc.LeavesAsync();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, l => l.Status == "rejected");
    }

    [Fact(DisplayName = "سلسلة موافقات من خطوتين: مدير ثم مالك، والرفض في أي خطوة يُنهي الطلب")]
    public async Task Leave_Approval_Chain()
    {
        var (fx, db, actor, svc, empId) = await Setup();
        await using var _fx = fx; await using var _db = db;
        var settings = new SettingsService(db);
        await settings.SetAsync(SettingsService.HrLeaveApprovalSteps, "2");

        var req = await svc.RequestLeaveAsync(actor, empId, "2027-04-01", "2027-04-03", "annual", null);
        Assert.True(req.Succeeded, req.Error);

        // الخطوة الأولى: تصبح بانتظار اعتماد المالك ولا تُعدّ معتمدة بعد
        var first = await svc.DecideLeaveAsync(actor, req.Value!.Id, true);
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal("pending_owner", first.Value!.Status);
        Assert.Equal(actor.UserName, first.Value.FirstApprovedBy);
        Assert.Null(first.Value.DecidedAtUtc);

        // الخطوة الثانية: اعتماد نهائي
        var second = await svc.DecideLeaveAsync(actor, req.Value.Id, true);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal("approved", second.Value!.Status);
        Assert.NotNull(second.Value.DecidedAtUtc);

        // الرفض يُنهي الطلب من أول خطوة
        var req2 = await svc.RequestLeaveAsync(actor, empId, "2027-05-01", "2027-05-02", "sick", null);
        Assert.True(req2.Succeeded, req2.Error);
        var rejected = await svc.DecideLeaveAsync(actor, req2.Value!.Id, false);
        Assert.True(rejected.Succeeded, rejected.Error);
        Assert.Equal("rejected", rejected.Value!.Status);
    }
}
