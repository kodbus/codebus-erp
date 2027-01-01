using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// قوالب الخط (طلب main ٢٧ ديسمبر): شاشة إدارة القوالب التي تملأ شاشة إنشاء الرحلة
/// بالاسم والمدينتين ووقت الانطلاق بضغطة واحدة. لا حذف: إيقاف وإرجاع فقط.
/// </summary>
[Authorize]
public class LineTemplatesController : Controller
{
    private readonly LineTemplateService _templates;

    public LineTemplatesController(LineTemplateService templates) => _templates = templates;

    [RequireCapability(Capability.CreateTrip)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var list = await _templates.ListAsync(actor, includeInactive: true, ct: ct);
        ViewData["CanManage"] = LineTemplateService.CanManage(actor);
        return View(list);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.CreateTrip)]
    public async Task<IActionResult> Save(int id, string? name, string? originCity, string? destinationCity,
        string? departureTime, decimal ticketPrice, int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _templates.SaveAsync(actor, id, name, originCity, destinationCity, departureTime, ticketPrice, officeId, ct);
        if (result.Succeeded) TempData["Success"] = id > 0 ? "حُفظ تعديل القالب." : "أُضيف القالب — يظهر الآن في شاشة إنشاء الرحلة.";
        else TempData["Error"] = result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.CreateTrip)]
    public async Task<IActionResult> Toggle(int id, bool active, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _templates.SetActiveAsync(actor, id, active, reason, ct);
        if (result.Succeeded) TempData["Success"] = active ? "أُرجع القالب إلى القائمة." : "أُوقف القالب — لم يُحذف، ويمكن إرجاعه.";
        else TempData["Error"] = result.Error;
        return RedirectToAction(nameof(Index));
    }
}
