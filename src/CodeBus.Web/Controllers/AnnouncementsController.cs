using CodeBus.Core.Data;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// الإعلان الإداري (أمر المالك ٢٩ ديسمبر): شاشة الكتابة والعدّاد للمالك والمدير،
/// وقراءة الإعلان من كل مكتب. لا ردّ من المكتب على الإعلان، ولا حذف — إخفاء فقط.
/// </summary>
[Authorize]
public class AnnouncementsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AnnouncementsController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    private AnnouncementService Svc() => new(_db, _clock, _audit);

    [Authorize(Roles = "Owner,Manager,Trainer")]
    public async Task<IActionResult> Index(CancellationToken ct = default)
    {
        ViewData["Rows"] = await Svc().ListAsync(ct);
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Owner,Manager,Trainer")]
    public async Task<IActionResult> Create(string? title, string? body, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().CreateAsync(actor, title, body, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "نُشر الإعلان وظهر عند كل المكاتب." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Owner,Manager,Trainer")]
    public async Task<IActionResult> Hide(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().HideAsync(actor, id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "أُخفي الإعلان وبقي سجله وقراءاته." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Owner,Manager,Trainer")]
    public async Task<IActionResult> Reads(int id, CancellationToken ct = default)
    {
        ViewData["Id"] = id;
        ViewData["Readers"] = await Svc().ReadersAsync(id, ct);
        ViewData["Offices"] = await Svc().OfficesAsync(id, ct);
        return View();
    }

    /// <summary>يُستدعى من الشريط: تسجيل أن هذا المستخدم رأى الإعلان.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Seen(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var office = actor.OfficeId is int oid
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid).Select(o => o.Name).FirstOrDefaultAsync(ct)
            : null;
        await Svc().MarkReadAsync(actor, id, office, ct);
        return Json(new { ok = true });
    }
}
