using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٦٦: كوبونات الخصم — إنشاء وإيقاف وتقرير استخدام. لا حذف.</summary>
[Authorize]
public class CouponsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;

    public CouponsController(CodeBusDbContext db, SettingsService settings, IAppClock clock)
    {
        _db = db; _settings = settings; _clock = clock;
    }

    private CouponService Svc() => new(_db, _settings, _clock);

    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageUsers);
        return View(await Svc().ListAsync(ct));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string? code, string? kind, decimal value, string? fromDate, string? toDate, int maxUses, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().SaveAsync(id, code, kind, value, fromDate, toDate, maxUses, note, actor.UserId, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var ok = await Svc().ToggleAsync(id, ct);
        TempData[ok ? "Success" : "Error"] = ok ? "تغيّرت حالة الكوبون." : "الكوبون غير موجود.";
        return RedirectToAction(nameof(Index));
    }
}
