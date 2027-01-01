using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>الحضور والانصراف: تسجيل يومي، كارت QR لكل موظف، وكشف حساب الموظف.</summary>
[Authorize]
public class AttendanceController : Controller
{
    private readonly AttendanceService _attendance;
    private readonly CollectionService _collections;
    private readonly OfficeService _offices;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public AttendanceController(AttendanceService attendance, CollectionService collections, OfficeService offices,
        SettingsService settings, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _attendance = attendance;
        _collections = collections;
        _offices = offices;
        _settings = settings;
        _db = db;
    }

    /// <summary>جدول الموظف: من ملفه إن وُجد، وإلا الجدول العام 09:00–01:00 (القديمة: empSched).</summary>
    private string _defStart = AttendanceService.DefaultStart;
    private string _defEnd = AttendanceService.DefaultEnd;

    private string ScheduleText(Employee emp)
    {
        var start = string.IsNullOrWhiteSpace(emp.StartTime) ? _defStart : emp.StartTime!;
        var end = string.IsNullOrWhiteSpace(emp.EndTime) ? _defEnd : emp.EndTime!;
        return $"{Time12(start)} - {Time12(end)}";
    }

    private static string Time12(string hhmm)
    {
        var parts = hhmm.Split(':');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return hhmm;
        var suffix = h < 12 ? "ص" : "م";
        var hour = ((h + 11) % 12) + 1;
        return $"{hour:00}:{m:00} {suffix}";
    }

    /// <summary>أسماء أيام العمل لعرضها في النافذة (القديمة: DAYS).</summary>
    public static readonly string[] WorkDayNamesPublic = { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };

    private static readonly string[] WorkDayNames = { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };

    /// <summary>إعدادات الخصم: سماح 10 دقائق · 1 ج.م لكل دقيقة · أقصى 120 ج.م يوميًا (القديمة: ATS).</summary>
    private async Task<(int Grace, decimal Rate, decimal Cap, string WorkDays, string? From, string Unit, string Start, string End)> AttendanceConfigAsync(CancellationToken ct)
    {
        var all = await _settings.AllAsync(ct);
        int grace = all.TryGetValue("att.grace", out var g) && int.TryParse(g, out var gi) ? gi : 10;
        decimal rate = all.TryGetValue("att.rate", out var r) && decimal.TryParse(r, out var ri) ? ri : 1m;
        decimal cap = all.TryGetValue("att.cap", out var c) && decimal.TryParse(c, out var ci) ? ci : 120m;
        var wd = all.TryGetValue("att.workdays", out var w) && !string.IsNullOrWhiteSpace(w) ? w : "0,1,2,3,4,5,6";
        var from = all.TryGetValue("att.from", out var f) && !string.IsNullOrWhiteSpace(f) ? f : null;
        var unit = all.TryGetValue("att.unit", out var u) && !string.IsNullOrWhiteSpace(u) ? u : "min";
        var start = all.TryGetValue("att.start", out var st) && !string.IsNullOrWhiteSpace(st) ? Norm(st) : AttendanceService.DefaultStart;
        var end = all.TryGetValue("att.end", out var en) && !string.IsNullOrWhiteSpace(en) ? Norm(en) : AttendanceService.DefaultEnd;
        return (grace, rate, cap, wd, from, unit, start, end);
    }

    /// <summary>يوحّد الوقت: 0900 / 9:00 / 09:00 → HH:MM (القديمة: attNorm).</summary>
    private static string Norm(string raw)
    {
        var d = new string(raw.Where(char.IsDigit).ToArray());
        if (d.Length == 3) d = "0" + d;
        if (d.Length != 4) return AttendanceService.DefaultStart;
        var h = int.Parse(d.Substring(0, 2)); var m = int.Parse(d.Substring(2, 2));
        if (h > 23 || m > 59) return AttendanceService.DefaultStart;
        return $"{h:00}:{m:00}";
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(string? date, int? officeId, string? tab, string? month, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var day = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd") : date!;
        var (grace, rate, cap, workDays, from, unit, defStart, defEnd) = await AttendanceConfigAsync(ct);
        _defStart = defStart; _defEnd = defEnd;
        var records = await _attendance.DayAsync(day, effectiveOffice, ct);
        var employees = await _collections.ListEmployeesAsync(effectiveOffice, true, ct);
        var workSet = workDays.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x.Trim(), out var n) ? n : -1).ToHashSet();
        var today = Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var rows = new List<AttendanceDayRow>();
        foreach (var emp in employees)
        {
            var rec = records.FirstOrDefault(r => r.EmployeeId == emp.Id);
            var inLocal = rec?.CheckInAtUtc is null ? (DateTime?)null : Fmt.ToCairo(rec!.CheckInAtUtc!.Value);
            var outLocal = rec?.CheckOutAtUtc is null ? (DateTime?)null : Fmt.ToCairo(rec!.CheckOutAtUtc!.Value);
            var isWorkingDay = DateTime.TryParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var dayDate) && workSet.Contains((int)dayDate.DayOfWeek);
            var late = rec?.LateMinutes ?? 0;
            var early = rec?.EarlyMinutes ?? 0;
            var chargeable = Math.Max(0, late - grace) + early;
            var ded = decimal.Round(chargeable * rate, 2);
            if (cap > 0 && ded > cap) ded = cap;
            string status, text, cls;
            if (inLocal is not null && late > grace) { status = "late"; text = "متأخر"; cls = "badge-warn"; }
            else if (inLocal is not null) { status = "present"; text = "حاضر"; cls = "badge-green"; }
            else if (!isWorkingDay) { status = "off"; text = "يوم راحة"; cls = "badge-gray"; }
            else if (string.CompareOrdinal(day, today) < 0) { status = "absent"; text = "غائب"; cls = "badge-red"; }
            else { status = "wait"; text = "لم يسجل"; cls = "badge-gray"; }
            rows.Add(new AttendanceDayRow
            {
                Employee = emp,
                Schedule = ScheduleText(emp),
                InUtc = rec?.CheckInAtUtc,
                OutUtc = rec?.CheckOutAtUtc,
                LateMinutes = late,
                EarlyMinutes = early,
                Deduction = ded,
                Status = status,
                StatusText = text,
                BadgeClass = cls,
                IsOff = status == "off"
            });
        }

        var monthKey = string.IsNullOrWhiteSpace(month) ? day[..7] : month!;
        var monthRecords = await _db.AttendanceRecords.AsNoTracking()
            .Where(a => !a.IsVoid && a.Date.StartsWith(monthKey) && (effectiveOffice == null || a.OfficeId == effectiveOffice))
            .Select(a => new { a.EmployeeId, a.Date, a.LateMinutes, a.EarlyMinutes, a.Deduction })
            .ToListAsync(ct);
        // أيام الغياب: أي يوم عمل مضى في الشهر بلا سجل ولا أجازة (القديمة: attMonth.abs)
        var monthStart = DateTime.TryParseExact(monthKey + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var mStart) ? mStart : Fmt.ToCairo(DateTime.UtcNow).Date;
        var monthEnd = mStart.AddMonths(1).AddDays(-1);
        var todayDate = Fmt.ToCairo(DateTime.UtcNow).Date;
        var lastCounted = monthEnd < todayDate ? monthEnd : todayDate.AddDays(-1);
        var all = await _settings.AllAsync(ct);
        var monthRows = employees.Select(emp =>
        {
            var mine = monthRecords.Where(r => r.EmployeeId == emp.Id).ToList();
            var leaveDays = LeaveDatesFor(all, emp).Where(d => d.StartsWith(monthKey)).ToList();
            var workedDays = mine.Select(r => r.Date).Distinct().ToHashSet();
            var absent = 0;
            for (var d = mStart; d <= lastCounted; d = d.AddDays(1))
            {
                if (!workSet.Contains((int)d.DayOfWeek)) continue;
                var key = d.ToString("yyyy-MM-dd");
                if (workedDays.Contains(key) || leaveDays.Contains(key)) continue;
                if (from is not null && string.CompareOrdinal(key, from) < 0) continue;
                absent++;
            }
            return new AttendanceMonthRow
            {
                Employee = emp,
                Schedule = ScheduleText(emp),
                PresentDays = workedDays.Count,
                LateCount = mine.Count(r => r.LateMinutes > grace),
                LateMinutes = mine.Sum(r => r.LateMinutes),
                AbsentDays = absent,
                LeaveDays = leaveDays.Count,
                Deduction = mine.Sum(r => decimal.Round(Math.Max(0, r.LateMinutes - grace) * rate + r.EarlyMinutes * rate, 2))
            };
        }).ToList();

        return View(new AttendanceViewModel
        {
            Date = day,
            Records = records,
            Employees = employees,
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            CanRegister = Permissions.Has(actor.Role, Capability.ViewTrips),
            Rows = rows,
            PresentCount = rows.Count(r => r.Status == "present"),
            LateCount = rows.Count(r => r.Status == "late"),
            AbsentCount = rows.Count(r => r.Status == "absent"),
            WaitingCount = rows.Count(r => r.Status == "wait"),
            TodayDeduction = rows.Sum(r => r.Deduction),
            Grace = grace,
            Rate = rate,
            Cap = cap,
            WorkDaysText = string.Join("، ", workDays.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x.Trim(), out var n) && n >= 0 && n < 7 ? WorkDayNames[n] : "").Where(x => x.Length > 0)),
            FromDate = from,
            Unit = unit,
            DefaultStart = defStart,
            DefaultEnd = defEnd,
            WorkDays = workDays.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x.Trim(), out var n) ? n : -1).Where(n => n >= 0 && n < 7).ToArray(),
            Tab = string.Equals(tab, "mon", StringComparison.OrdinalIgnoreCase) ? "mon" : "day",
            Month = monthKey,
            MonthRows = monthRows
        });
    }

    /// <summary>أيام الأجازة المسجّلة للموظف (القديمة: DB.leaves) — تُحفظ في الإعدادات باسم att.leave.&lt;employeeId&gt;.</summary>
    private static IReadOnlyList<string> LeaveDatesFor(Dictionary<string, string> all, Employee emp)
    {
        if (!all.TryGetValue("att.leave." + emp.Id, out var raw) || string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length == 10).ToList();
    }

    /// <summary>حفظ إعدادات الخصم (القديمة: attCfgForm).</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveConfig(int grace, decimal rate, decimal cap, string[]? workdays, string? from, string? date, string? unit, string? start, string? end, CancellationToken ct)
    {
        var wd = workdays is { Length: > 0 } ? string.Join(",", workdays) : "0,1,2,3,4,5,6";
        await _settings.SetAsync("att.unit", string.IsNullOrWhiteSpace(unit) ? "min" : unit!, ct);
        await _settings.SetAsync("att.start", Norm(string.IsNullOrWhiteSpace(start) ? "0900" : start!), ct);
        await _settings.SetAsync("att.end", Norm(string.IsNullOrWhiteSpace(end) ? "0100" : end!), ct);
        await _settings.SetAsync("att.grace", Math.Max(0, grace).ToString(), ct);
        await _settings.SetAsync("att.rate", Math.Max(0m, rate).ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        await _settings.SetAsync("att.cap", Math.Max(0m, cap).ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        await _settings.SetAsync("att.workdays", wd, ct);
        await _settings.SetAsync("att.from", from ?? string.Empty, ct);
        TempData["Success"] = "تم حفظ إعدادات الخصم.";
        return RedirectToAction(nameof(Index), new { date });
    }

    /// <summary>تصحيح حضور وانصراف موظف في يوم (القديمة: attFix).</summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Fix(int employeeId, string date, string? inTime, string? outTime, CancellationToken ct)
    {
        var (grace, rate, cap, _, _, _, _, _) = await AttendanceConfigAsync(ct);
        var result = await _attendance.UpdateTimesAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, date, inTime, outTime, grace, rate, cap, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تصحيح سجل الحضور." : result.Error;
        return RedirectToAction(nameof(Index), new { date });
    }

    /// <summary>كارت QR للموظف — يمسحه المشرف من الهاتف فيفتح شاشة التسجيل.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Card(int id, CancellationToken ct)
    {
        var token = await _attendance.QrTokenAsync(id, ct);
        var url = $"{Request.Scheme}://{Request.Host}/Attendance/Scan?t={token}";
        return File(CodeBus.Web.Pdf.CodeBusPdf.QrPng(url), "image/png");
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Scan(string? t, CancellationToken ct)
    {
        var employee = await _attendance.FindByQrAsync(t ?? string.Empty, ct);
        return View(new ScanViewModel { Employee = employee, Token = t ?? string.Empty });
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckIn(int employeeId, string? source, CancellationToken ct)
    {
        var result = await _attendance.CheckInAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId,
            string.IsNullOrWhiteSpace(source) ? "manual" : source!, null, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم تسجيل الحضور — تأخير {result.Value!.LateMinutes} دقيقة."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckOut(int employeeId, CancellationToken ct)
    {
        var result = await _attendance.CheckOutAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم تسجيل الانصراف — انصراف مبكر {result.Value!.EarlyMinutes} دقيقة، خصم {Fmt.Money(result.Value!.Deduction)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewAudit)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Void(int id, string? reason, CancellationToken ct)
    {
        var result = await _attendance.VoidAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُلغي سجل الحضور بسبب مكتوب." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Statement(int employeeId, string? from, string? to, CancellationToken ct)
    {
        var today = Fmt.ToCairo(DateTime.UtcNow);
        var fromDate = string.IsNullOrWhiteSpace(from) ? new DateTime(today.Year, today.Month, 1).ToString("yyyy-MM-dd") : from!;
        var toDate = string.IsNullOrWhiteSpace(to) ? today.ToString("yyyy-MM-dd") : to!;
        var statement = await _attendance.StatementAsync(employeeId, fromDate, toDate, ct);
        return View(statement);
    }
}
