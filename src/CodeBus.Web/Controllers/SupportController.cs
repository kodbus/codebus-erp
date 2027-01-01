using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// طلب دعم من المكتب للمكتب الرئيسي (أمر المالك ٢٦ ديسمبر — الفكرة ٦ من ست): حالة عاجلة مع رقم الرحلة
/// والراكب ونص المشكلة، تُسجَّل وتُنبَّه الإدارة، وتُغلق بحالة بلا حذف.
/// </summary>
[Authorize]
public class SupportController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public SupportController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private SupportRequestService Svc() => new(_db, _clock, _audit);

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["Rows"] = await Svc().ListAsync(actor, ct);
        ViewData["SeesAll"] = actor.SeesAllOffices;
        ViewData["Trips"] = await _db.Trips.AsNoTracking().Where(t => t.Status != TripStatus.Cancelled)
            .OrderByDescending(t => t.DepartureAtUtc).Take(40).ToListAsync(ct);
        return View();
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int? tripId, string? passengerName, string? problem, string? phone, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().CreateAsync(actor, tripId, passengerName, problem, phone, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// زر «أحتاج مساعدة» (أمر المالك ٢٨ ديسمبر): ضغطة واحدة بلا كتابة شرح.
    /// يُسجَّل الطلب باسم الموظف ومكتبه والشاشة التي هو فيها والساعة، ويُنبَّه المدير/المالك، ثم يعود لنفس الشاشة.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> QuickHelp(string? screen, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var now = _clock.UtcNow;
        var officeName = actor.OfficeId is int oid
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid).Select(o => o.Name).FirstOrDefaultAsync(ct)
            : null;
        var problem = SupportRequestService.QuickHelpProblem(actor.UserName, officeName, screen, now);
        var (ok, message) = await Svc().CreateAsync(actor, null, null, problem, null, ct);
        TempData[ok ? "Success" : "Error"] = ok
            ? "✅ وصل طلب المساعدة للمدير باسمك ومكتبك والشاشة التي أنت فيها — لا حاجة لكتابة شرح."
            : message;
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)) return Redirect(returnUrl!);
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Answer(int id, string? answer, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().AnswerAsync(actor, id, answer, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().CloseAsync(actor, id, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}
