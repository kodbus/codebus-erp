using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>لوحة حركة تشغيل اليوم (طلب المالك ٢٤ ديسمبر): مؤشرات + جدول رحلات اليوم + إجراءات.</summary>
[Authorize]
public class OperationsController : Controller
{
    private readonly OperationsService _operations;
    private readonly TripService _trips;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public OperationsController(OperationsService operations, TripService trips,
        CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _operations = operations; _trips = trips; _db = db; _clock = clock;
    }

    /// <summary>
    /// البند ٩٢ — تخطيط الحافلات والسائقين آليًا: شاشة مراجعة فقط.
    /// تعرض اقتراحًا لكل رحلة بلا حافلة أو سائق، مع سبب الامتناع، ولا تكتب شيئًا حتى يضغط المستخدم «تثبيت».
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpGet]
    public async Task<IActionResult> Plan(string? date, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new AutoPlanService(_db, _clock, new AuditService(_db, _clock));
        ViewBag.CanApply = Permissions.Has(actor.Role, Capability.CreateTrip);
        ViewData["PlanDate"] = string.IsNullOrWhiteSpace(date) ? Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd") : date;
        return View(await svc.PlanAsync(actor, date, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyPlan(int tripId, int? busId, int? driverId, string? date, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new AutoPlanService(_db, _clock, new AuditService(_db, _clock))
            .ApplyAsync(actor, tripId, busId, driverId, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? "ثُبّت الإسناد بعد إعادة الفحص."
            : r.Error;
        return RedirectToAction(nameof(Plan), new { date });
    }

    /// <summary>
    /// شاشة الانطلاق في المحطة (أمر المالك ٣٠ ديسمبر): الرحلات القادمة من محطة بعينها خلال الساعات القادمة،
    /// بوقتها وخطها وحافلتها والمقاعد المتاحة — للراكب الواقف على الشاشة، وتُحدَّث وحدها كل دقيقة.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpGet]
    public async Task<IActionResult> Departures(int? stationId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var now = _clock.UtcNow;
        var horizon = now.AddHours(24);
        var q = _db.Trips.AsNoTracking()
            .Where(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc >= now && t.DepartureAtUtc <= horizon);
        if (!actor.SeesAllOffices && actor.OfficeId is int officeId) q = q.Where(t => t.OfficeId == officeId);
        var trips = await q.OrderBy(t => t.DepartureAtUtc).Take(60).ToListAsync(ct);

        var ids = trips.Select(t => t.Id).ToList();
        var sold = await _trips.SoldCountsAsync(ids, ct);
        var stations = await _db.Stations.AsNoTracking().Where(s => s.IsActive)
            .OrderBy(s => s.Order).ThenBy(s => s.Id).Select(s => new { s.Id, s.Name, s.Time }).ToListAsync(ct);
        var stationNames = stations.ToDictionary(s => s.Id, s => s.Name);

        var rows = new List<CodeBus.Web.Models.DepartureRow>();
        foreach (var t in trips)
        {
            // بوابة الصعود: أول محطة صعود مسجَّلة للرحلة، وإلا مدينة القيامة.
            var boardId = CodeBus.Core.Services.TripService.StationIdsOf(t.BoardStationsJson).FirstOrDefault();
            if (stationId is int filter && filter > 0 && boardId != filter) continue;
            var boardName = boardId > 0 && stationNames.TryGetValue(boardId, out var bn) ? bn : t.OriginCity;
            var boardTime = stations.FirstOrDefault(s => s.Id == boardId)?.Time;
            var taken = sold.TryGetValue(t.Id, out var sc) ? sc : 0;
            rows.Add(new CodeBus.Web.Models.DepartureRow(t.Id, Fmt.Time12(t.DepartureAtUtc), t.LineName,
                string.IsNullOrWhiteSpace(t.BusNumber) ? "—" : t.BusNumber, boardName,
                string.IsNullOrWhiteSpace(boardTime) ? null : Fmt.Time12Of(boardTime!), Math.Max(0, t.SeatCapacity - taken), t.Status.Ar()));
        }
        return View(new CodeBus.Web.Models.DeparturesViewModel
        {
            Rows = rows,
            Stations = stations.Select(s => (s.Id, s.Name)).ToList(),
            StationId = stationId,
            Day = Fmt.ToCairo(now).ToString("dd/MM/yyyy")
        });
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpGet]
    public async Task<IActionResult> Index(string? date, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var board = await _operations.TodayAsync(actor, date, ct);
        return View(new CodeBus.Web.Models.OperationsBoardViewModel
        {
            Board = board,
            Roster = await _operations.RosterAsync(actor, date, ct),
            CanAct = Permissions.Has(actor.Role, Capability.ChangeTripStatus)
        });
    }
}
