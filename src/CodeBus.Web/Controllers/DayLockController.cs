using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>قفل اليوم بعد التقفيل (الفكرة ٤): القفل والفتح للمالك، والفتح بسبب مكتوب.</summary>
[RequireCapability(Capability.ManageFleet)]
public class DayLockController : Controller
{
    private readonly DayLockService _svc;

    public DayLockController(DayLockService svc) => _svc = svc;

    public async Task<IActionResult> Index(CancellationToken ct)
        => View(await _svc.RecentAsync(60, ct));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Lock(string day, CancellationToken ct)
    {
        if (!DateTime.TryParse(day, out var d))
        {
            TempData["Error"] = "تاريخ غير صحيح.";
            return RedirectToAction(nameof(Index));
        }
        var r = await _svc.LockAsync(User.ToActor(Machine.Describe(HttpContext)), d.Date, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? $"قُفل يوم {day} — لا تعديل على مستنداته إلا بفتح مسجَّل." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unlock(string day, string? reason, CancellationToken ct)
    {
        var r = await _svc.UnlockAsync(User.ToActor(Machine.Describe(HttpContext)), day, reason, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? $"فُتح يوم {day} — والسبب مسجَّل باسمك." : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
