using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// محادثة المكاتب الداخلية (أمر المالك ٢٦ ديسمبر): رسائل داخل البرنامج بين المكاتب،
/// تُربط اختياريًا برحلة أو حافلة، وتُوجَّه لمكتب أو مجموعة. لا حذف — الإلغاء بحالة.
/// </summary>
[Authorize]
public class OfficeChatController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public OfficeChatController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private OfficeMessageService Svc() => new(_db, _clock, _audit);

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(bool mine = false, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.OfficeId;
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct));
        // المالك بلا مكتب: يخاطب كل المكاتب، وقائمته لا تبقى فارغة أبدًا (عطل الحيّة ٢٧ ديسمبر).
        var targets = offices.Where(o => o.Id != officeId).ToList();
        if (targets.Count == 0 && actor.SeesAllOffices) targets = offices.ToList();
        ViewData["Offices"] = targets;
        var mainOffice = actor.OfficeId is null && actor.SeesAllOffices ? await Svc().MainOfficeAsync(ct) : null;
        ViewData["Groups"] = OfficeMessageService.Groups;
        ViewData["Mine"] = mine;
        ViewData["Rows"] = await Svc().InboxAsync(actor, mine, ct);
        ViewData["MyOffice"] = officeId is int id ? offices.FirstOrDefault(o => o.Id == id)?.Name
            : (actor.SeesAllOffices ? (mainOffice?.Name ?? "المكتب الرئيسي") : null);
        ViewData["SeesAll"] = actor.SeesAllOffices;
        ViewData["Trips"] = await _db.Trips.AsNoTracking()
            .Where(t => t.Status != TripStatus.Cancelled)
            .OrderByDescending(t => t.DepartureAtUtc).Take(40).ToListAsync(ct);
        ViewData["Buses"] = await _db.Buses.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Number).Take(100).ToListAsync(ct);
        return View();
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(int? toOfficeId, string? toGroup, int? tripId, int? busId, string? body, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().SendAsync(actor, toOfficeId, toGroup, tripId, busId, body, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Read(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        await Svc().MarkReadAsync(actor, id, ct);
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().CancelAsync(actor, id, reason, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>شارة عدد غير المقروء في القائمة الجانبية.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> UnreadJson(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        return Json(new { count = await Svc().UnreadAsync(actor, ct) });
    }

    /// <summary>من قرأ ومن لم يقرأ — للإدارة وحدها.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Reads(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!actor.SeesAllOffices) return Forbid();
        ViewData["Status"] = await Svc().ReadStatusAsync(id, ct);
        ViewData["MessageId"] = id;
        return View();
    }
}
