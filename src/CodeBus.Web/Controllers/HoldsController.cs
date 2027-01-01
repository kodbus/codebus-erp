using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// البند ٧١: شاشة «الحجوزات المؤقتة» — كل الحجوزات السارية الآن مع مدتها، والعدّاد على بند القائمة يقرأ منها.
/// </summary>
[Authorize]
public class HoldsController : Controller
{
    private readonly HoldService _holds;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public HoldsController(HoldService holds, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _holds = holds; _db = db; _clock = clock;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        var trips = await _db.Trips.AsNoTracking().Select(t => new { t.Id, t.OfficeId, t.LineName }).ToListAsync(ct);
        var rows = new List<(HoldService.Hold Hold, string Trip, string Office, int OfficeId)>();
        await _holds.EnsureTableAsync(ct);
        foreach (var trip in trips)
        {
            if (!actor.SeesAllOffices && actor.OfficeId is int mine && trip.OfficeId != mine) continue;
            foreach (var h in await _holds.ActiveAsync(trip.Id, ct))
                rows.Add((h, trip.LineName ?? "", offices.FirstOrDefault(o => o.Id == trip.OfficeId)?.Name ?? "", trip.OfficeId));
        }
        ViewData["Now"] = _clock.UtcNow;
        return View(rows.OrderBy(x => x.Hold.ExpiresAtUtc).ToList());
    }

    /// <summary>تحرير حجز مؤقت بيد الموظف (الكرسي يعود متاحًا).</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Release(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _holds.ReleaseAsync(id, actor, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُرِّر الحجز المؤقت وعاد الكرسي إلى المتاح." : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
