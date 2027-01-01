using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٧: تسويات نهاية الخدمة — مسودة تُراجع ثم تُعتمد فتُصرف.</summary>
[Authorize]
[RequireCapability(Capability.ViewAdmin)]
public class EndOfServiceController : Controller
{
    private readonly EndOfServiceService _eos;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public EndOfServiceController(EndOfServiceService eos, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _eos = eos; _db = db; _clock = clock;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Rows"] = await _eos.ListAsync(ct);
        ViewData["Employees"] = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        ViewData["Reasons"] = EndOfServiceService.Reasons;
        ViewData["Today"] = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        return View();
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, int employeeId, string? hireDate, string? lastWorkingDate, string? reason,
        decimal leaveDays, decimal gratuityDaysPerYear, decimal? gratuityOverride, decimal otherDues, decimal deductions,
        string? note, CancellationToken ct)
    {
        var r = await _eos.SaveDraftAsync(User.ToActor(Machine.Describe(HttpContext)), id, employeeId, hireDate,
            lastWorkingDate, reason, leaveDays, gratuityDaysPerYear, gratuityOverride, otherDues, deductions, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (id > 0 ? "حُفظت التسوية (مسودة)." : "أُنشئت التسوية (مسودة) — راجعها ثم اعتمدها للصرف.") : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, bool stopEmployee, CancellationToken ct)
    {
        var r = await _eos.ApproveAsync(User.ToActor(Machine.Describe(HttpContext)), id, stopEmployee, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"اعتُمدت التسوية وصُرفت من الخزينة: {Fmt.Money(r.Value)}" + (stopEmployee ? " — وأُوقف الموظف." : ".")
            : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
