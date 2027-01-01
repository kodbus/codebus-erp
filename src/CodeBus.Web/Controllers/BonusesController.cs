using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٨: المكافآت والحوافز — مسودة، ثم اعتماد (نقدًا أو مع المرتب).</summary>
[Authorize]
[RequireCapability(Capability.ViewAdmin)]
public class BonusesController : Controller
{
    private readonly BonusService _bonuses;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public BonusesController(BonusService bonuses, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _bonuses = bonuses; _db = db;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Rows"] = await _bonuses.ListAsync(ct);
        ViewData["Employees"] = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        ViewData["Kinds"] = BonusService.Kinds;
        ViewData["Month"] = PayrollService.CurrentPeriod();
        return View();
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, int employeeId, string? kind, decimal amount, string? reason,
        string? forMonth, bool withPayroll, CancellationToken ct)
    {
        var r = await _bonuses.SaveDraftAsync(User.ToActor(Machine.Describe(HttpContext)), id, employeeId, kind, amount, reason, forMonth, withPayroll, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (id > 0 ? "حُفظ تعديل المكافأة (مسودة)." : "أُضيفت المكافأة (مسودة) — اعتمدها للصرف.") : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, CancellationToken ct)
    {
        var r = await _bonuses.ApproveAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value!.WithPayroll
                ? $"اعتُمدت المكافأة، وتُصرف مع مرتب {r.Value.ForMonth}."
                : $"اعتُمدت المكافأة وصُرفت من الخزينة: {Fmt.Money(r.Value.Amount)}")
            : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
