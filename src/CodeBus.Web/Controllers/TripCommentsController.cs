using CodeBus.Core.Data;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تعليقات الرحلة (أمر المالك ٢٩ ديسمبر): زر «ملاحظات» على كرت الرحلة وفي صفحتها يفتح تعليقات تلك الرحلة.
/// يكتب فيها المدير والمحاسب وكل مكتب، بالاسم والمكتب والوقت، والحذف يبقي علامة «حُدفت».
/// </summary>
[Authorize]
public class TripCommentsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public TripCommentsController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    private TripCommentService Svc() => new(_db, _clock, _audit);

    public async Task<IActionResult> Index(int id, CancellationToken ct = default)
    {
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (trip is null) return NotFound();
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["Trip"] = trip;
        ViewData["Rows"] = await Svc().ListAsync(actor, id, ct);
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int id, string? body, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().AddAsync(actor, id, body, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "أُضيف التعليق." : r.Error;
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, int tripId, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().DeleteAsync(actor, id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "حُذف التعليق وبقيت علامته." : r.Error;
        return RedirectToAction(nameof(Index), new { id = tripId });
    }
}
