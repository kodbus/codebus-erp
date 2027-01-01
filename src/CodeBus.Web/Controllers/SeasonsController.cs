using CodeBus.Core.Domain;
using CodeBus.Core.Data;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٦٦: المواسم (فترات أسعار) — إضافة وإيقاف. لا حذف.</summary>
[Authorize]
public class SeasonsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public SeasonsController(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    private SeasonService Svc() => new(_db, _clock);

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
    public async Task<IActionResult> Save(int id, string? name, string? fromDate, string? toDate, string? kind, decimal percent, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().SaveAsync(id, name, fromDate, toDate, kind, percent, note, actor.UserId, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var ok = await Svc().ToggleAsync(id, ct);
        TempData[ok ? "Success" : "Error"] = ok ? "تغيّرت حالة الموسم." : "الموسم غير موجود.";
        return RedirectToAction(nameof(Index));
    }
}
