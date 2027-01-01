using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// مسودات الحجز (البند ١٩): كل موظف يرى مسوداته وحدها. لا تُصدر تذكرة ولا تمسّ أي مبلغ، وتنتهي بعد ٢٤ ساعة.
/// </summary>
[RequireCapability(Capability.BookTicket)]
public class DraftsController : Controller
{
    private readonly BookingDraftService _drafts;
    private readonly CodeBusDbContext _db;

    public DraftsController(BookingDraftService drafts, CodeBusDbContext db)
    {
        _drafts = drafts;
        _db = db;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        await _drafts.PurgeExpiredAsync(ct);
        var rows = await _drafts.MineAsync(actor, null, ct);
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => rows.Select(r => r.TripId).Contains(t.Id))
            .Select(t => new { t.Id, t.LineName, t.DepartureAtUtc })
            .ToListAsync(ct);
        ViewBag.TripLabels = trips.ToDictionary(t => t.Id,
            t => t.LineName + " — " + CodeBus.Core.Services.Fmt.DateTime12(t.DepartureAtUtc));
        return View(rows);
    }

    /// <summary>مسودات المستخدم لهذه الرحلة — تُقرأ من شاشة البيع في المتصفح.</summary>
    [HttpGet]
    public async Task<IActionResult> Mine(int tripId, CancellationToken ct)
    {
        var rows = await _drafts.MineAsync(User.ToActor(Machine.Describe(HttpContext)), tripId, ct);
        return Json(rows.Select(d => new { d.Id, d.TripId, d.PassengerName, d.PassengerPhone, d.Seats, d.Paid, d.Note, savedAt = d.SavedAtUtc, expiresAt = d.ExpiresAtUtc }));
    }

    /// <summary>حفظ من شاشة البيع (fetch) — يعيد JSON بدل تحويل الصفحة.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveJson(int tripId, string? passengerName, string? phone, string? seats, decimal? paid, string? note, CancellationToken ct)
    {
        var r = await _drafts.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), tripId, passengerName, phone, seats, paid, note, ct);
        return Json(new { ok = r.Succeeded, error = r.Error, id = r.Value?.Id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int tripId, string? passengerName, string? phone, string? seats, decimal? paid, string? note, CancellationToken ct)
    {
        var r = await _drafts.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), tripId, passengerName, phone, seats, paid, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? "حُفظت المسودة — لا تذكرة ولا مبلغ. تُحذف وحدها بعد ٢٤ ساعة."
            : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var r = await _drafts.DeleteAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "حُذفت المسودة." : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
