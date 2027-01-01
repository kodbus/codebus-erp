using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// طلب مقعد من مكتب آخر (أمر المالك ٢٦ ديسمبر — الفكرة ٣ من ست): طلب، قبول/رفض، وسجل الطرفين.
/// لا حجز بلا قبول، ولا يُغيَّر حجز قائم، ولا حذف.
/// </summary>
[Authorize]
public class SeatRequestsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public SeatRequestsController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private SeatRequestService Svc() => new(_db, _clock, _audit);

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["Rows"] = await Svc().ListAsync(actor, ct);
        ViewData["SeesAll"] = actor.SeesAllOffices;
        ViewData["MyOffice"] = actor.OfficeId;
        var upcoming = _db.Trips.AsNoTracking().Where(t => t.Status != TripStatus.Cancelled);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) upcoming = upcoming.Where(t => t.OfficeId != oid);
        ViewData["Trips"] = await upcoming.OrderBy(t => t.DepartureAtUtc).Take(60).ToListAsync(ct);
        return View();
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int tripId, int count, string? passengerName, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message, _) = await Svc().CreateAsync(actor, tripId, count, passengerName, note, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Accept(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().AcceptAsync(actor, id, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().RejectAsync(actor, id, reason, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int id, string? reference, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().SettleAsync(actor, id, reference, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().CancelAsync(actor, id, reason, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}
