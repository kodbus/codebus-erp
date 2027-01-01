using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الإجازات والطلبات (أمر main ٢٥ ديسمبر): سلسلة موافقات مدير ثم مالك، وطلب المدير يتخطى خطوة المدير،
/// ولا يُغلق الطلب مرتين، ولا حذف.
/// </summary>
public class LeaveRequestTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Owner, Actor Manager, Employee Emp, LeaveService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "LV1", Name = "مكتب إجازات", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "lvOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var manager = new AppUser { UserName = "lvMgr", FullName = "المدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, manager);
        await db.SaveChangesAsync();
        var emp = new Employee { FullName = "موظف الإجازة", Job = "محصل", Salary = 5000m, IsActive = true, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return new Fx(fx, db,
            new Actor(owner.Id, "lvOwner", Role.Owner, "اختبار", office.Id),
            new Actor(manager.Id, "lvMgr", Role.Manager, "اختبار", office.Id),
            emp, new LeaveService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "طلب إجازة: رقم مستند LV- وعدد أيام صحيح وحالة معلَّق")]
    public async Task Creates_Request_With_Number_And_Days()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var from = new DateTime(2027, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc);
        var r = await f.Svc.CreateAsync(f.Manager, f.Emp.Id, "annual", from, to, "سفر");
        Assert.True(r.Succeeded, r.Error);
        Assert.StartsWith("LV-20261225-", r.Value!.Number);
        Assert.Equal(3, r.Value!.Days);
        Assert.Equal(LeaveStatus.Pending, r.Value!.Status);
    }

    [Fact(DisplayName = "السلسلة: المدير يوافق ⇒ بانتظار المالك، والمالك يعتمد ⇒ معتمد")]
    public async Task Manager_Then_Owner_Chain()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var req = (await f.Svc.CreateAsync(f.Manager, f.Emp.Id, "sick",
            new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 1, 11, 0, 0, 0, DateTimeKind.Utc), null)).Value!;

        var step1 = await f.Svc.DecideAsync(f.Manager, req.Id, true);
        Assert.True(step1.Succeeded, step1.Error);
        Assert.Equal(LeaveStatus.ManagerApproved, step1.Value!.Status);

        var step2 = await f.Svc.DecideAsync(f.Owner, req.Id, true);
        Assert.True(step2.Succeeded, step2.Error);
        Assert.Equal(LeaveStatus.Approved, step2.Value!.Status);
        Assert.NotNull(step2.Value!.OwnerAtUtc);

        var again = await f.Svc.DecideAsync(f.Owner, req.Id, true);
        Assert.False(again.Succeeded);
        Assert.Equal("already_closed", again.Code);
    }

    [Fact(DisplayName = "المالك يعتمد مباشرة (يتخطى خطوة المدير)، والرفض يُغلق الطلب بملاحظة")]
    public async Task Owner_Skips_Manager_And_Reject_Closes()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var a = (await f.Svc.CreateAsync(f.Owner, f.Emp.Id, "unpaid",
            new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc), null)).Value!;
        var ok = await f.Svc.DecideAsync(f.Owner, a.Id, true);
        Assert.Equal(LeaveStatus.Approved, ok.Value!.Status);

        var b = (await f.Svc.CreateAsync(f.Manager, f.Emp.Id, "other",
            new DateTime(2027, 2, 5, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 2, 6, 0, 0, 0, DateTimeKind.Utc), null)).Value!;
        var no = await f.Svc.DecideAsync(f.Manager, b.Id, false, "ضغط عمل");
        Assert.True(no.Succeeded, no.Error);
        Assert.Equal(LeaveStatus.Rejected, no.Value!.Status);
        Assert.Equal("ضغط عمل", no.Value!.DecisionNote);
        Assert.Equal(2, (await f.Svc.ListAsync(null, null)).Count);   // لا حذف
    }
}
