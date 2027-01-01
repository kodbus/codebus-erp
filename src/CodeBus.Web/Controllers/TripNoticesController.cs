using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تنبيه وصول الحافلة وتأخرها (أمر المالك ٢٦ ديسمبر — الفكرة ٤ من ست): المكتب أو السائق يضغط
/// «وصلت» أو «تأخرت ٣٠ دقيقة» فيصل التنبيه لمكاتب الخط. لا يمنع إقلاعًا ولا بيعًا، ولا حذف.
/// </summary>
[Authorize]
public class TripNoticesController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public TripNoticesController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private TripNoticeService Svc() => new(_db, _clock, _audit);

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["Rows"] = await Svc().RecentAsync(actor, 100, ct);
        var trips = _db.Trips.AsNoTracking().Where(t => t.Status != TripStatus.Cancelled);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) trips = trips.Where(t => t.OfficeId == oid);
        ViewData["Trips"] = await trips.OrderByDescending(t => t.DepartureAtUtc).Take(40).ToListAsync(ct);
        return View();
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Raise(int tripId, string? kind, int delayMinutes, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().RaiseAsync(actor, tripId, kind, delayMinutes, note, ct);
        TempData[ok ? "Success" : "Error"] = message;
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

    private PassengerDelayService Delay() => new(_db, _clock, _audit);

    /// <summary>
    /// البند ١٠: إشعار الركاب بتأخر الرحلة. يُحضَّر آليًا عند تسجيل التأخر،
    /// وهذه الشاشة تعرض رسالة كل راكب وزر واتساب لكل واحد وتسجيل الإبلاغ.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Passengers(int? tripId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var trips = _db.Trips.AsNoTracking().Where(t => t.Status != TripStatus.Cancelled);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) trips = trips.Where(t => t.OfficeId == oid);
        var list = await trips.OrderByDescending(t => t.DepartureAtUtc).Take(60).ToListAsync(ct);
        var trip = tripId is null ? list.FirstOrDefault() : list.FirstOrDefault(t => t.Id == tripId) ?? list.FirstOrDefault();
        ViewData["Trips"] = list;
        ViewData["Trip"] = trip;
        ViewData["Rows"] = trip is null ? new List<PassengerDelayService.Row>() : await Delay().ForTripAsync(trip.Id, ct);
        return View();
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PreparePassengers(int tripId, int delayMinutes, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message, _) = await Delay().PrepareAsync(actor, tripId, delayMinutes, reason, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Passengers), new { tripId });
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkPassengerNotified(int id, int tripId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Delay().MarkNotifiedAsync(actor, id, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Passengers), new { tripId });
    }
}
