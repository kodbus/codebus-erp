using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تتبّع الحافلات من أجهزة eTrack (أمر المالك ٢٧ ديسمبر): المفتاح والربط والمزامنة بيد المالك.
/// كلمة المرور تُحفظ مشفّرة على الخادم ولا تظهر في أي شاشة — الشاشة تقول «محفوظة» أو «غير محفوظة».
/// </summary>
[RequireCapability(Capability.ManageFleet)]
public class ETrackController : Controller
{
    private readonly ETrackService _svc;
    private readonly ETrackSettingsService _settings;

    public ETrackController(ETrackService svc, ETrackSettingsService settings)
    {
        _svc = svc;
        _settings = settings;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // شاشة المفتاح والربط للمالك وحده (لا تُعرض ولا تُقرأ لغيره).
        if (User.ToActor(Machine.Describe(HttpContext)).Role is not (Role.Owner or Role.Trainer))
            return RedirectToAction("Denied", "Home", new { code = 403 });
        var cfg = await _settings.GetAsync(ct);
        var devices = await _svc.DevicesAsync(ct);
        ViewData["LinkStatus"] = CodeBus.Web.Controllers.FleetController.TrackingStatusText(cfg, devices.Count);
        ViewBag.Config = cfg;
        ViewBag.Devices = devices;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(bool enabled, string? account, string? customerId, int pollMinutes, int oilThresholdKm, string? password, string? manualToken, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "إعدادات التتبّع من صلاحية المالك فقط.";
            return RedirectToAction(nameof(Index));
        }
        await _settings.SaveAsync(enabled, account ?? "", customerId ?? "", pollMinutes, oilThresholdKm, ct);
        if (!string.IsNullOrWhiteSpace(password)) await _settings.SetPasswordAsync(password.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(manualToken)) await _settings.SetManualTokenAsync(manualToken, ct);
        TempData["Success"] = !string.IsNullOrWhiteSpace(manualToken)
            ? "حُفظت الإعدادات والتوكن الجاهز (مشفّرًا) — يُستخدم بدل الدخول."
            : string.IsNullOrWhiteSpace(password) ? "حُفظت إعدادات التتبّع." : "حُفظت الإعدادات وكلمة المرور مشفّرة على الخادم.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Link(string imei, string label, string? busNumber, string? portalDeviceId, double? startOdometerKm, CancellationToken ct)
    {
        var r = await _svc.LinkAsync(User.ToActor(Machine.Describe(HttpContext)), imei, label, busNumber, portalDeviceId, startOdometerKm, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? $"رُبط الجهاز «{r.Value!.Label}» بحافلة {r.Value.BusNumber ?? "—"}." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unlink(int id, CancellationToken ct)
    {
        var r = await _svc.UnlinkAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "أُلغي ربط الجهاز (يبقى في السجل، لا يُحذف)." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncNow(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "المزامنة الفورية من صلاحية المالك فقط.";
            return RedirectToAction(nameof(Index));
        }
        await _settings.ClearPauseAsync(ct);   // الضغط اليدوي يتجاوز التهدئة
        var r = await _svc.SyncAsync(ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"تمّت المزامنة — تحدّث {r.Value} جهازًا."
            : (r.Code == "permission"
                ? "أوقف eTrack القراءة بخطأ صلاحية (10007) — نطلب من شركة البطل تفعيل الـAPI. " + r.Error
                : r.Error);
        return RedirectToAction(nameof(Index));
    }
}
