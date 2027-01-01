using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// أمر المالك ١ يناير ٢٠٢٧: شاشة «تصفير الحركات» — للمالك وحده، بحجب في الخادم لا في الشاشة.
/// تعرض معاينة الأعداد أولًا، ثم التنفيذ بكلمة «تصفير» ونسخة احتياطية تلقائية.
/// </summary>
[Authorize]
public class ResetController : Controller
{
    private readonly DataResetService _reset;
    private readonly TripPurgeService _purge;

    public ResetController(DataResetService reset, TripPurgeService purge) { _reset = reset; _purge = purge; }

    private bool IsOwner => User.ToActor(Machine.Describe(HttpContext)).Role == Role.Owner;

    /// <summary>حذف نهائي لرحلة فحص بكل ما تعلّق بها — للمالك وحده (أمر ١:٥٤).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PurgeTrip(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role != Role.Owner)
            return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح", message = "حذف الرحلات نهائيًا للمالك وحده." });
        var r = await _purge.PurgeAsync(actor, id, reason, ct);
        TempData[r.Succeeded ? "ResetMsg" : "ResetErr"] = r.Succeeded
            ? "حُذفت الرحلة وكل ما تعلّق بها. النسخة: " + r.Value!.Split('|')[0] + " — " + (r.Value!.Split('|').Length > 1 ? r.Value!.Split('|')[1] : "")
            : r.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>حذف نهائي لمحطة فحص بكل خطوطها — للمالك وحده.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PurgeStation(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role != Role.Owner)
            return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح", message = "حذف المحطات نهائيًا للمالك وحده." });
        var r = await _purge.PurgeStationAsync(actor, id, ct);
        TempData[r.Succeeded ? "ResetMsg" : "ResetErr"] = r.Succeeded ? "حُذفت المحطة وخطوطها. النسخة: " + r.Value : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Index(bool includeTrips, CancellationToken ct)
    {
        if (!IsOwner)
            return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح", message = "تصفير الحركات للمالك وحده." });
        ViewData["Title"] = "تصفير الحركات";
        ViewData["IncludeTrips"] = includeTrips;
        ViewData["Counts"] = await _reset.PreviewAsync(includeTrips, ct);
        ViewData["Kept"] = CodeBus.Core.Services.DataResetService.Kept;
        ViewData["Msg"] = TempData["ResetMsg"] as string;
        ViewData["Err"] = TempData["ResetErr"] as string;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Execute(string? word, bool includeTrips, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role != Role.Owner)
            return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح", message = "تصفير الحركات للمالك وحده." });

        var r = await _reset.ExecuteAsync(actor, word, includeTrips, ct);
        if (r.Succeeded)
        {
            var parts = r.Value!.Split('|');
            TempData["ResetMsg"] = $"تم التصفير. النسخة الاحتياطية: {parts[0]} — المحذوف: {(parts.Length > 1 ? parts[1] : "")}";
        }
        else TempData["ResetErr"] = r.Error;
        return RedirectToAction(nameof(Index), new { includeTrips });
    }
}
