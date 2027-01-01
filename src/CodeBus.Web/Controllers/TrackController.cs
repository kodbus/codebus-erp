using CodeBus.Core.Data;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تتبع الشحنة برابط عام (أمر المالك ٢٥ ديسمبر): يفتحه المستلم أو المرسل بلا تسجيل دخول،
/// ويعرض حالة الشحنة ومحطتيها وعدد الطرود فقط — **بلا أي اسم أو رقم هاتف أو مبلغ**.
/// </summary>
[AllowAnonymous]
public class TrackController : Controller
{
    private readonly CodeBusDbContext _db;

    public TrackController(CodeBusDbContext db) => _db = db;

    [HttpGet("/Track/{token}")]
    public async Task<IActionResult> Index(string token, CancellationToken ct)
    {
        var svc = new ShipmentService(_db, HttpContext.RequestServices.GetRequiredService<IAppClock>(),
            new AuditService(_db, HttpContext.RequestServices.GetRequiredService<IAppClock>()));
        var view = await svc.TrackAsync(token, ct);
        if (view is null) return NotFound();
        ViewData["Company"] = (await new SettingsService(_db).BrandAsync(ct)).Company;
        ViewData["Reply"] = TempData["TrackReply"];
        ViewData["Token"] = token;
        return View(view);
    }

    /// <summary>
    /// ردّ المستلم من صفحة التتبع (أمر المالك ٣٠ ديسمبر): ثلاثة أزرار فقط، بلا اسم ولا رقم ولا مبلغ.
    /// POST بلا تسجيل دخول، محمي برمز الحماية، ويكتب حالة واحدة فقط.
    /// </summary>
    [HttpPost("/Track/{token}/respond")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Respond(string token, string? answer, string? note, CancellationToken ct)
    {
        var svc = new ShipmentService(_db, HttpContext.RequestServices.GetRequiredService<IAppClock>(),
            new AuditService(_db, HttpContext.RequestServices.GetRequiredService<IAppClock>()));
        var (ok, msg) = await svc.ReceiverRespondAsync(token, answer, note, ct);
        TempData["TrackReply"] = (ok ? "ok:" : "err:") + msg;
        return Redirect("/Track/" + token);
    }
}
