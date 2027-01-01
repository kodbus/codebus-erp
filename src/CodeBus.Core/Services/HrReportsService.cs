using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٥٩: تقارير موارد بشرية مجمّعة — كل الأرقام محسوبة من السجلات القائمة، ولا رقم يُقدَّر.
/// </summary>
public sealed class HrReportsService
{
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public HrReportsService(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    public sealed record Summary(
        int Employees, int Active, int Inactive, int WithTeam, int WithoutTeam,
        int DocsExpiring, int DocsExpired, int PendingLeaves, int UpcomingApprovedLeaves,
        int AttendanceRecords, int Devices);

    public sealed record OfficeRow(string Office, int Total, int Active, int NoTeam, decimal Salaries);

    public sealed record AttendanceRow(int EmployeeId, string Name, string Office,
        int PresentDays, int LateMinutes, int EarlyMinutes, decimal Deduction, int VoidRecords);

    public sealed record PayrollRow(int EmployeeId, string Name, string Job, decimal Basic, decimal Allowances,
        int AbsenceDays, int LateMinutes, decimal Deduction, decimal Insurance, decimal Advances, decimal Net);

    public async Task<Summary> SummaryAsync(CancellationToken ct = default)
    {
        var cairoToday = _clock.UtcNow.AddHours(2).Date;
        var today = cairoToday.ToString("yyyy-MM-dd");
        var soon = cairoToday.AddDays(30).ToString("yyyy-MM-dd");
        var employees = await _db.Employees.AsNoTracking().ToListAsync(ct);
        var docs = await _db.EmployeeDocuments.AsNoTracking().Where(d => d.IsActive).ToListAsync(ct);
        var leaves = await _db.EmployeeLeaves.AsNoTracking().ToListAsync(ct);
        return new Summary(
            Employees: employees.Count,
            Active: employees.Count(e => e.IsActive),
            Inactive: employees.Count(e => !e.IsActive),
            WithTeam: employees.Count(e => e.TeamId != null),
            WithoutTeam: employees.Count(e => e.TeamId == null),
            DocsExpiring: docs.Count(d => d.ExpiresOn != null && d.ExpiresOn.Value.ToString("yyyy-MM-dd").CompareTo(today) >= 0
                                        && d.ExpiresOn.Value.ToString("yyyy-MM-dd").CompareTo(soon) <= 0),
            DocsExpired: docs.Count(d => d.ExpiresOn != null && d.ExpiresOn.Value.ToString("yyyy-MM-dd").CompareTo(today) < 0),
            PendingLeaves: leaves.Count(l => l.Status == "pending"),
            UpcomingApprovedLeaves: leaves.Count(l => l.Status == "approved" && l.ToDate.CompareTo(today) >= 0),
            AttendanceRecords: await _db.AttendanceRecords.CountAsync(a => !a.IsVoid, ct),
            Devices: await _db.FingerprintDevices.CountAsync(ct));
    }

    public async Task<List<OfficeRow>> ByOfficeAsync(CancellationToken ct = default)
    {
        var rows = await _db.Employees.AsNoTracking()
            .Select(e => new { e.OfficeId, e.IsActive, e.TeamId, e.Salary, OfficeName = e.Office != null ? e.Office.Name : null })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.OfficeName ?? "بلا مكتب")
            .Select(g => new OfficeRow(g.Key, g.Count(), g.Count(x => x.IsActive), g.Count(x => x.TeamId == null), g.Sum(x => x.Salary)))
            .OrderByDescending(r => r.Total).ToList();
    }

    public async Task<List<AttendanceRow>> AttendanceAsync(string from, string to, CancellationToken ct = default)
    {
        var recs = await _db.AttendanceRecords.AsNoTracking()
            .Where(a => string.Compare(a.Date, from) >= 0 && string.Compare(a.Date, to) <= 0)
            .Select(a => new { a.EmployeeId, a.IsVoid, a.LateMinutes, a.EarlyMinutes, a.Deduction,
                               Name = a.Employee != null ? a.Employee.FullName : "",
                               OfficeName = a.Employee != null && a.Employee.Office != null ? a.Employee.Office.Name : null })
            .ToListAsync(ct);
        return recs.GroupBy(r => r.EmployeeId)
            .Select(g => new AttendanceRow(g.Key, g.First().Name, g.First().OfficeName ?? "بلا مكتب",
                g.Count(x => !x.IsVoid), g.Where(x => !x.IsVoid).Sum(x => x.LateMinutes),
                g.Where(x => !x.IsVoid).Sum(x => x.EarlyMinutes), g.Where(x => !x.IsVoid).Sum(x => x.Deduction),
                g.Count(x => x.IsVoid)))
            .OrderByDescending(r => r.PresentDays).ToList();
    }

    /// <summary>أرقام المرتبات لشهر معيّن — تُقرأ من جدول المرتبات نفسه (بلا أي اعتماد أو صرف).</summary>
    public async Task<(string Period, int WorkDays, List<PayrollRow> Rows, decimal TotalNet)> PayrollAsync(string? period, CancellationToken ct = default)
    {
        var p = string.IsNullOrWhiteSpace(period) ? _clock.UtcNow.AddHours(2).ToString("yyyy-MM") : period!.Trim();
        var sheet = await new PayrollSheetService(_db, _settings, _clock).BuildAsync(p, null, ct);
        var rows = sheet.Rows.Select(r => new PayrollRow(r.EmployeeId, r.Name, r.Job, r.Basic, r.Allowances,
            r.AbsenceDays, r.LateMinutes, r.Deduction, r.Insurance, r.Advances, r.Net)).ToList();
        return (sheet.Period, sheet.WorkDays, rows, sheet.TotalNet);
    }
}
