using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٤٨: جدول ورديات أسبوعي لكل موظف، وإجازات تُطلب وتُعتمد بلا حذف.</summary>
[Authorize]
[RequireCapability(Capability.ManageUsers)]
public class ShiftsController : Controller
{
    private readonly ShiftPlanService _shifts;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly SettingsService _settings;

    public ShiftsController(ShiftPlanService shifts, CodeBus.Core.Data.CodeBusDbContext db, SettingsService settings)
    {
        _shifts = shifts;
        _db = db;
        _settings = settings;
    }

    public async Task<IActionResult> Index(string? week, CancellationToken ct)
    {
        var start = ShiftPlanService.MondayOf(week);
        if (start.Length == 0) start = ShiftPlanService.MondayOf(Fmt.ToCairo(DateTime.UtcNow).ToString("yyyy-MM-dd"));
        var startDate = DateTime.ParseExact(start, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var days = Enumerable.Range(0, 7).Select(i => startDate.AddDays(i)).ToList();

        ViewData["WeekStart"] = start;
        ViewData["Days"] = days;
        ViewData["PrevWeek"] = startDate.AddDays(-7).ToString("yyyy-MM-dd");
        ViewData["NextWeek"] = startDate.AddDays(7).ToString("yyyy-MM-dd");
        ViewData["Employees"] = await _db.Employees.AsNoTracking().Where(e => e.IsActive)
            .OrderBy(e => e.FullName).ToListAsync(ct);

        var cells = await _shifts.WeekAsync(start, ct);
        ViewData["Cells"] = cells.ToDictionary(c => (c.EmployeeId, c.Date), c => c.ShiftType);
        ViewData["Leaves"] = await _shifts.LeavesAsync(60, ct);
        ViewData["ApprovalSteps"] = await _settings.GetAsync(SettingsService.HrLeaveApprovalSteps, "1", ct);
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCell(int employeeId, string? date, string? shiftType, string? note, string? week, CancellationToken ct)
    {
        var result = await _shifts.SaveCellAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, date, shiftType, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُفظت الوردية: {ShiftPlan.TypeName(result.Value!.ShiftType)} — {result.Value.Date}"
            : result.Error;
        return RedirectToAction(nameof(Index), new { week });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestLeave(int employeeId, string? from, string? to, string? kind, string? note, string? week, CancellationToken ct)
    {
        var result = await _shifts.RequestLeaveAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, from, to, kind, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "سُجّل طلب الإجازة، وينتظر الاعتماد." : result.Error;
        return RedirectToAction(nameof(Index), new { week });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DecideLeave(int id, bool approve, string? week, CancellationToken ct)
    {
        var result = await _shifts.DecideLeaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, approve, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (approve ? "اعتُمدت الإجازة." : "رُفضت الإجازة، والطلب باقٍ في السجل.")
            : result.Error;
        return RedirectToAction(nameof(Index), new { week });
    }

    /// <summary>البند ٥٠: عدد خطوات اعتماد الإجازة — خطوة واحدة للمالك أو خطوتان (مدير ثم مالك).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveApprovalSteps(int steps, string? week, CancellationToken ct)
    {
        if (steps != 2) steps = 1;
        await _settings.SetAsync(SettingsService.HrLeaveApprovalSteps, steps.ToString(), ct);
        TempData["Success"] = steps == 2 ? "سلسلة الاعتماد: خطوتان — مدير ثم مالك." : "سلسلة الاعتماد: خطوة واحدة — المالك مباشرة.";
        return RedirectToAction(nameof(Index), new { week });
    }
}
