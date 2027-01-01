using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تنبيهات الحركات الحساسة للمالك (الفكرة ٢، أمر المالك ٢٧ ديسمبر):
/// خصم كبير · تعديل أجرة · إلغاء تذكرة · فتح خزنة. القناة داخل البرنامج فقط، بلا إرسال خارجي.
/// </summary>
[RequireCapability(Capability.ManageFleet)]
public class AlertsController : Controller
{
    private readonly AlertService _alerts;
    private readonly SettingsService _settings;

    public AlertsController(AlertService alerts, SettingsService settings)
    {
        _alerts = alerts; _settings = settings;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var rows = await _alerts.RecentAsync(200, ct);
        ViewData["Threshold"] = await _alerts.DiscountThresholdAsync(ct);
        ViewData["Unread"] = rows.Count(r => !r.IsRead);
        return View(rows);
    }

    [HttpGet]
    public async Task<IActionResult> UnreadJson(CancellationToken ct)
        => Json(new { count = await _alerts.UnreadCountAsync(ct) });

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(CancellationToken ct)
    {
        await _alerts.MarkAllReadAsync(ct);
        TempData["Success"] = "عُدّت كل التنبيهات مقروءة.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>تعديل عتبة «الخصم الكبير» من الشاشة نفسها (قيمة معقولة قابلة للتعديل بلا نشر).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetThreshold(decimal percent, CancellationToken ct)
    {
        if (percent is < 1m or > 100m)
        {
            TempData["Error"] = "العتبة بين ١٪ و١٠٠٪.";
            return RedirectToAction(nameof(Index));
        }
        await _alerts.SetDiscountThresholdAsync(percent, ct);
        TempData["Success"] = $"عتبة الخصم الكبير صارت {percent:0.##}٪ — تُطبَّق على الحجوزات القادمة.";
        return RedirectToAction(nameof(Index));
    }
}
