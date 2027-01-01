using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class HrReportsTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-hrrep-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task Summary_counts_employees_documents_and_leaves()
    {
        using var db = Db();
        var office = new Office { Name = "مكتب الجيزة" };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var a = new Employee { FullName = "أحمد", OfficeId = office.Id, Salary = 6000, IsActive = true, TeamId = 1 };
        var b = new Employee { FullName = "سعيد", OfficeId = office.Id, Salary = 4000, IsActive = false };
        db.Employees.AddRange(a, b); await db.SaveChangesAsync();
        db.EmployeeDocuments.AddRange(
            new EmployeeDocument { EmployeeId = a.Id, Title = "بطاقة", ExpiresOn = new DateTime(2027, 1, 10), IsActive = true },
            new EmployeeDocument { EmployeeId = a.Id, Title = "شهادة", ExpiresOn = new DateTime(2026, 12, 1), IsActive = true });
        db.EmployeeLeaves.AddRange(
            new EmployeeLeave { EmployeeId = a.Id, FromDate = "2027-01-05", ToDate = "2027-01-06", Status = "pending" },
            new EmployeeLeave { EmployeeId = a.Id, FromDate = "2027-02-01", ToDate = "2027-02-02", Status = "approved" });
        await db.SaveChangesAsync();

        var svc = new HrReportsService(db, new SettingsService(db), new Clock());
        var s = await svc.SummaryAsync();
        Assert.Equal(2, s.Employees);
        Assert.Equal(1, s.Active);
        Assert.Equal(1, s.Inactive);
        Assert.Equal(1, s.WithTeam);
        Assert.Equal(1, s.WithoutTeam);
        Assert.Equal(1, s.DocsExpiring);   // 2027-01-10 داخل ٣٠ يومًا من 2026-12-25
        Assert.Equal(1, s.DocsExpired);    // 2026-12-01
        Assert.Equal(1, s.PendingLeaves);
        Assert.Equal(1, s.UpcomingApprovedLeaves);
    }

    [Fact]
    public async Task Attendance_ignores_void_records_and_groups_per_employee()
    {
        using var db = Db();
        var office = new Office { Name = "مكتب سوهاج" };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var e = new Employee { FullName = "منى", OfficeId = office.Id, Salary = 5000, IsActive = true };
        db.Employees.Add(e); await db.SaveChangesAsync();
        db.AttendanceRecords.AddRange(
            new AttendanceRecord { EmployeeId = e.Id, OfficeId = office.Id, Date = "2026-12-01", LateMinutes = 10, Deduction = 5 },
            new AttendanceRecord { EmployeeId = e.Id, OfficeId = office.Id, Date = "2026-12-02", LateMinutes = 5, EarlyMinutes = 15, Deduction = 7 },
            new AttendanceRecord { EmployeeId = e.Id, OfficeId = office.Id, Date = "2026-12-03", LateMinutes = 90, IsVoid = true, VoidReason = "خطأ" });
        await db.SaveChangesAsync();

        var svc = new HrReportsService(db, new SettingsService(db), new Clock());
        var rows = await svc.AttendanceAsync("2026-12-01", "2026-12-31");
        var row = Assert.Single(rows);
        Assert.Equal("منى", row.Name);
        Assert.Equal(2, row.PresentDays);
        Assert.Equal(15, row.LateMinutes);
        Assert.Equal(15, row.EarlyMinutes);
        Assert.Equal(12m, row.Deduction);
        Assert.Equal(1, row.VoidRecords);
    }

    [Fact]
    public async Task ByOffice_groups_and_sums_salaries()
    {
        using var db = Db();
        var o1 = new Office { Name = "مكتب أ", Code = "A1" };
        var o2 = new Office { Name = "مكتب ب", Code = "B1" };
        db.Offices.AddRange(o1, o2); await db.SaveChangesAsync();
        db.Employees.AddRange(
            new Employee { FullName = "١", OfficeId = o1.Id, Salary = 3000 },
            new Employee { FullName = "٢", OfficeId = o1.Id, Salary = 2000 },
            new Employee { FullName = "٣", OfficeId = o2.Id, Salary = 1000, IsActive = false });
        await db.SaveChangesAsync();

        var svc = new HrReportsService(db, new SettingsService(db), new Clock());
        var rows = await svc.ByOfficeAsync();
        var first = rows.First(r => r.Office == "مكتب أ");
        Assert.Equal(2, first.Total);
        Assert.Equal(5000m, first.Salaries);
        Assert.Equal(0, rows.First(r => r.Office == "مكتب ب").Active);
    }
}
