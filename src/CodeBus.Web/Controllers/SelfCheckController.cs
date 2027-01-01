using System.Net;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// الفحص الذاتي بضغطة (طلب المالك ٢٧ ديسمبر): يمرّ على شاشات النظام بجلسة المستخدم نفسه،
/// ويسجّل لكل شاشة (تعمل / خطأ) مع رمز الحالة، ويحفظ النتيجة لبطاقة «حال النظام». قراءة فقط.
/// </summary>
[RequireCapability(Capability.ManageFleet)]
public class SelfCheckController : Controller
{
    private readonly SelfCheckService _self;
    private readonly SettingsService _settings;

    public SelfCheckController(SelfCheckService self, SettingsService settings)
    {
        _self = self; _settings = settings;
    }

    /// <summary>يظهر للأدوار التي ترى كل المكاتب فقط (المالك والمدير) — عبر صلاحية إدارة الأسطول.</summary>
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var items = await _self.LastDetailsAsync(ct);
        ViewData["Last"] = items;
        return View(items ?? Array.Empty<SelfCheckService.Item>());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Run(CancellationToken ct)
    {
        var items = new List<SelfCheckService.Item>();
        // جلسة المستخدم نفسه: ننسخ كوكي الطلب الحالي حتى تُفحص الشاشات بصلاحياته الحقيقية.
        var cookie = Request.Headers["Cookie"].ToString();
        using var handler = new HttpClientHandler
        {
            // الخادم يخاطب نفسه على نفس المضيف — الشهادة مقبولة داخل العملية فقط.
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
            AllowAutoRedirect = false
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri($"{Request.Scheme}://{Request.Host}"), Timeout = TimeSpan.FromSeconds(25) };
        if (!string.IsNullOrWhiteSpace(cookie)) http.DefaultRequestHeaders.Add("Cookie", cookie);

        foreach (var (path, name) in SelfCheckService.Screens)
        {
            try
            {
                using var resp = await http.GetAsync(path, ct);
                var code = (int)resp.StatusCode;
                var ok = code is >= 200 and < 400;
                items.Add(new SelfCheckService.Item(path, name, code, ok, ok ? null : $"رمز {code}"));
            }
            catch (Exception ex)
            {
                items.Add(new SelfCheckService.Item(path, name, 0, false, ex.Message));
            }
        }

        var result = await _self.SaveAsync(items, ct);
        TempData[result.Failures == 0 ? "Success" : "Error"] = "الفحص الذاتي: " + result.Summary;
        return RedirectToAction(nameof(Index));
    }
}
