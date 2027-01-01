using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>جدول الرحلات الأسبوعي: ضبط مرة واحدة وتوليد رحلات الأسبوع.</summary>
[Authorize]
public class SchedulesController : Controller
{
    private readonly ScheduleService _schedules;
    private readonly OfficeService _offices;
    private readonly FleetService _fleet;
    private readonly IAppClock _clock;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public SchedulesController(ScheduleService schedules, OfficeService offices, FleetService fleet, IAppClock clock,
        CodeBus.Core.Data.CodeBusDbContext db)
    {
        _schedules = schedules; _offices = offices; _fleet = fleet; _clock = clock; _db = db;
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(string? week, int? edit, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var weekStart = ScheduleService.WeekStart(today);
        if (!string.IsNullOrWhiteSpace(week) && Fmt.TryParseCairo(week, "00:00", out var parsed))
            weekStart = ScheduleService.WeekStart(Fmt.ToCairo(parsed).Date);

        var schedules = await _schedules.ListAsync(actor, ct);
        var buses = await _fleet.ListBusesAsync(actor, actor.OfficeId, ct);
        var drivers = await _fleet.ListDriversAsync(actor, actor.OfficeId, ct);

        var weekStartUtc = Fmt.FromCairo(weekStart);
        var weekEndUtc = Fmt.FromCairo(weekStart.AddDays(7));
        var generated = await _db.Trips.AsNoTracking().Where(t => t.ScheduleId != null && t.DepartureAtUtc >= weekStartUtc && t.DepartureAtUtc < weekEndUtc)
                .Select(t => new { t.ScheduleId, t.DepartureAtUtc, t.Status }).ToListAsync(ct);
        var weekTrips = generated
            .GroupBy(t => (ScheduleId: t.ScheduleId!.Value, Day: Fmt.ToCairo(t.DepartureAtUtc).ToString("yyyy-MM-dd")))
            .ToDictionary(g => g.Key, g => g.First().Status);

        return View(new ScheduleViewModel
        {
            Schedules = schedules,
            WeekStart = weekStart,
            Buses = buses,
            Drivers = drivers,
            Offices = await _offices.ListAsync(true, ct),
            Supervisors = await _db.Supervisors.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.FullName).ToListAsync(ct),
            EditId = edit,
            CanEdit = Permissions.Has(actor.Role, Capability.CreateTrip),
            OfficeId = actor.OfficeId,
            WeekTrips = weekTrips
        });
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(TripSchedule model, int[]? days, CancellationToken ct)
    {
        if (days is not null) model.DaysMask = days.Aggregate(0, (mask, bit) => mask | bit);
        var result = await _schedules.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "حُفظ الجدول. اضغط «أنشئ رحلات الأسبوع» لتوليد الرحلات."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var result = await _schedules.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تغيير حالة الجدول." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var result = await _schedules.DeleteAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُذف الجدول." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.CreateTrip)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Generate(string? week, int? id, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var weekStart = ScheduleService.WeekStart(today);
        if (!string.IsNullOrWhiteSpace(week) && Fmt.TryParseCairo(week, "00:00", out var parsed))
            weekStart = ScheduleService.WeekStart(Fmt.ToCairo(parsed).Date);

        var result = await _schedules.GenerateWeekAsync(User.ToActor(Machine.Describe(HttpContext)), weekStart, id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُنشئت {Fmt.Int(result.Value)} رحلة لهذا الأسبوع."
            : result.Error;
        return RedirectToAction(nameof(Index), new { week = weekStart.ToString("yyyy-MM-dd") });
    }
}
