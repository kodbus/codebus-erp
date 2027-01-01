using CodeBus.Core.Domain;
using System.Text;
using CodeBus.Core.Data;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٩: تقارير موارد بشرية مجمّعة — قراءة فقط، لا تكتب أي سجل.</summary>
[Authorize]
[RequireCapability(Capability.ViewTrips)]
public class HrReportsController : Controller
{
    private readonly HrReportsService _hr;
    private readonly IAppClock _clock;

    public HrReportsController(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _hr = new HrReportsService(db, settings, clock);
        _clock = clock;
    }

    public async Task<IActionResult> Index(string? period, string? from, string? to, CancellationToken ct = default)
    {
        var today = _clock.UtcNow.AddHours(2).Date;
        var p = string.IsNullOrWhiteSpace(period) ? today.ToString("yyyy-MM") : period!.Trim();
        var f = string.IsNullOrWhiteSpace(from) ? p + "-01" : from!.Trim();
        var t = string.IsNullOrWhiteSpace(to) ? today.ToString("yyyy-MM-dd") : to!.Trim();

        ViewData["Period"] = p;
        ViewData["From"] = f;
        ViewData["To"] = t;
        ViewData["Summary"] = await _hr.SummaryAsync(ct);
        ViewData["ByOffice"] = await _hr.ByOfficeAsync(ct);
        ViewData["Attendance"] = await _hr.AttendanceAsync(f, t, ct);
        var payroll = await _hr.PayrollAsync(p, ct);
        ViewData["PayrollPeriod"] = payroll.Period;
        ViewData["PayrollWorkDays"] = payroll.WorkDays;
        ViewData["PayrollRows"] = payroll.Rows;
        ViewData["PayrollTotalNet"] = payroll.TotalNet;
        return View();
    }

    /// <summary>تصدير جدول الحضور والمرتبات CSV — بترميز UTF-8 مع BOM ليفتح عربيًا في Excel.</summary>
    public async Task<IActionResult> Export(string? period, string? from, string? to, CancellationToken ct = default)
    {
        var today = _clock.UtcNow.AddHours(2).Date;
        var p = string.IsNullOrWhiteSpace(period) ? today.ToString("yyyy-MM") : period!.Trim();
        var f = string.IsNullOrWhiteSpace(from) ? p + "-01" : from!.Trim();
        var t = string.IsNullOrWhiteSpace(to) ? today.ToString("yyyy-MM-dd") : to!.Trim();

        var sb = new StringBuilder();
        sb.AppendLine("الموظف,المكتب,أيام حضور,دقائق تأخير,دقائق انصراف مبكر,خصم,سجلات ملغاة");
        foreach (var r in await _hr.AttendanceAsync(f, t, ct))
            sb.AppendLine($"{r.Name},{r.Office},{r.PresentDays},{r.LateMinutes},{r.EarlyMinutes},{r.Deduction},{r.VoidRecords}");
        sb.AppendLine();
        var payroll = await _hr.PayrollAsync(p, ct);
        sb.AppendLine($"جدول مرتبات {payroll.Period}");
        sb.AppendLine("الموظف,الوظيفة,الأساسي,البدلات,أيام غياب,دقائق تأخير,خصم,تأمينات,سلف,الصافي");
        foreach (var r in payroll.Rows)
            sb.AppendLine($"{r.Name},{r.Job},{r.Basic},{r.Allowances},{r.AbsenceDays},{r.LateMinutes},{r.Deduction},{r.Insurance},{r.Advances},{r.Net}");
        sb.AppendLine($",,,إجمالي الصافي,,,,,,{payroll.TotalNet}");

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv", $"HR-{p}.csv");
    }
}
