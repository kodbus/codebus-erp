using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// سجل المفقودات (أمر المالك ٢٥ ديسمبر): تسجيل الغرض الذي يُعثر عليه في حافلة، وربطه بالرحلة،
/// ومتابعته حتى التسليم أو الإعدام. لا حذف، وكل تغيير حالة بسطر تدقيق.
/// </summary>
[Authorize]
public class LostItemsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public LostItemsController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    { _db = db; _audit = audit; _clock = clock; }

    private LostItemService Svc() => new(_db, _clock, _audit);

    public async Task<IActionResult> Index(string? status, string? from, string? to, string? q, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        DateTime? fromUtc = DateTime.TryParse(from, out var f) ? Fmt.FromCairo(f.Date) : null;
        DateTime? toUtc = DateTime.TryParse(to, out var t) ? Fmt.FromCairo(t.Date.AddDays(1)) : null;
        var list = await Svc().ListAsync(scope, status, fromUtc, toUtc, q, ct);
        ViewData["Status"] = status;
        ViewData["From"] = from;
        ViewData["To"] = to;
        ViewData["Q"] = q;
        ViewData["Buses"] = await _db.Buses.AsNoTracking().Where(b => b.IsActive)
            .OrderBy(b => b.Number).Select(b => new { b.Id, b.Number }).ToListAsync(ct);
        return View(list);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string description, string foundAt, int? busId, string? storagePlace,
        string? foundByName, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!DateTime.TryParse(foundAt, out var found))
            found = Fmt.ToCairo(_clock.UtcNow);
        var result = await Svc().CreateAsync(actor, new LostItemService.CreateInput(
            description, Fmt.FromCairo(found), busId, null, null, null, storagePlace, foundByName, note), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل الغرض برقم {result.Value!.Number}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Deliver(int id, string receiverName, string? receiverPhone, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().DeliverAsync(actor, id, receiverName, receiverPhone, false, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "سُجّل تسليم الغرض لصاحبه." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Dispose(int id, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().DeliverAsync(actor, id, string.Empty, null, true, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "سُجّل إعدام الغرض." : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
