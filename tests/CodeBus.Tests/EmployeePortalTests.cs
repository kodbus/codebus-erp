using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// بوابة الموظف الذاتية (أمر المالك ٢٤ ديسمبر): يرى يومه وطلباته ومرتبه وحضوره وورديات أسبوعين،
/// ويسجّل حضوره وانصرافه بنفسه فقط.
/// </summary>
public class EmployeePortalTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Me, Actor Other, Employee Employee);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc)); // ١٠ ص القاهرة
        var db = await fx.CreateAsync();
        var office = new Office { Code = "MP", Name = "مكتب البوابة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var me = new AppUser { UserName = "empMe", FullName = "موظف البوابة", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var other = new AppUser { UserName = "empOther", FullName = "زميل", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(me, other);
        await db.SaveChangesAsync();
        var emp = new Employee { FullName = "موظف البوابة", Phone = "01000000111", Job = "موظف حجز", Salary = 5000m, OfficeId = office.Id, IsActive = true, UserId = me.Id, StartTime = "09:00", EndTime = "17:00", CreatedAtUtc = fx.Clock.UtcNow };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();
        return new Fx(fx, db, office,
            new Actor(me.Id, "empMe", Role.BookingClerk, "اختبار", office.Id),
            new Actor(other.Id, "empOther", Role.BookingClerk, "اختبار", office.Id), emp);
    }

    [Fact(DisplayName = "البوابة: الموظف يرى ورديات أسبوعين ويومه، ويسجّل حضوره وانصرافه بنفسه")]
    public async Task Portal_Loads_And_Self_CheckIn_Out()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var attendance = new AttendanceService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock));
        var portal = new EmployeePortalService(f.Ctx, attendance, f.Db.Clock);

        var data = await portal.LoadAsync(f.Me);
        Assert.NotNull(data.Employee);
        Assert.Equal(f.Employee.Id, data.Employee!.Id);
        Assert.Equal(14, data.Upcoming.Count);
        Assert.Equal(data.Today, data.Upcoming[0].Date);
        Assert.Null(data.TodayRecord);

        var cin = await portal.CheckInAsync(f.Me);
        Assert.True(cin.Succeeded, cin.Error);
        var afterIn = await portal.LoadAsync(f.Me);
        Assert.NotNull(afterIn.TodayRecord);

        var cout = await portal.CheckOutAsync(f.Me);
        Assert.True(cout.Succeeded, cout.Error);
        var afterOut = await portal.LoadAsync(f.Me);
        Assert.NotNull(afterOut.TodayRecord!.CheckOutAtUtc);
        Assert.Single(await f.Ctx.AttendanceRecords.Where(a => a.EmployeeId == f.Employee.Id).ToListAsync());
    }

    [Fact(DisplayName = "البوابة: طلباتي تعرض طلبات الموظف وحده، وحساب غير مرتبط بموظف لا يسجّل حضورًا")]
    public async Task Portal_Shows_Only_My_Requests_And_Requires_Employee_Link()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var attendance = new AttendanceService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock));
        var portal = new EmployeePortalService(f.Ctx, attendance, f.Db.Clock);
        var approvals = new ApprovalService(f.Ctx, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);

        await approvals.CreateAsync(f.Me, ApprovalService.Disbursement, "طلب الموظف", 100m, f.Office.Id, null, 1);
        await approvals.CreateAsync(f.Other, ApprovalService.Disbursement, "طلب الزميل", 200m, f.Office.Id, null, 1);

        var (_, mine) = await approvals.ListAsync(f.Me, "mine");
        Assert.Single(mine);
        Assert.Equal("طلب الموظف", mine[0].Request.Title);

        var stranger = new Actor(9999, "noemployee", Role.BookingClerk, "اختبار", f.Office.Id);
        var blocked = await portal.CheckInAsync(stranger);
        Assert.False(blocked.Succeeded);
        Assert.Equal("no_employee", blocked.Code);
        var empty = await portal.LoadAsync(stranger);
        Assert.Null(empty.Employee);
        Assert.Empty(empty.Upcoming);
    }
}
