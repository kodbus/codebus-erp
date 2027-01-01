using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٥: تقويم العطلات الرسمية وعطلات الشركة.</summary>
[Authorize]
[RequireCapability(Capability.ManageUsers)]
public class HolidaysController : Controller
{
    private readonly HolidayService _holidays;
    private readonly IAppClock _clock;

    public HolidaysController(HolidayService holidays, IAppClock clock)
    {
        _holidays = holidays; _clock = clock;
    }

    public async Task<IActionResult> Index(int? year, bool inactive, CancellationToken ct)
    {
        var y = year is > 2000 and < 2100 ? year!.Value : Fmt.ToCairo(_clock.UtcNow).Year;
        ViewData["Year"] = y;
        ViewData["Inactive"] = inactive;
        ViewData["Kinds"] = HolidayService.Kinds;
        ViewData["Rows"] = await _holidays.ListAsync(y, inactive, ct);
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string? name, string? date, string? kind, bool isPaid, string? note, int? year, CancellationToken ct)
    {
        var r = await _holidays.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, date, kind, isPaid, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (id > 0 ? "حُفظ تعديل العطلة." : "أُضيفت العطلة إلى التقويم.") : r.Error;
        return RedirectToAction(nameof(Index), new { year });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, int? year, CancellationToken ct)
    {
        var r = await _holidays.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value!.IsActive ? "أُعيد تفعيل العطلة." : "أُوقفت العطلة، وبقيت في التقويم.") : r.Error;
        return RedirectToAction(nameof(Index), new { year });
    }
}
