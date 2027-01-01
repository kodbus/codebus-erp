using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>المصروفات: وقود وصيانة وعامة، كل مصروف بحركة خزينة خارج.</summary>
[Authorize]
public class ExpensesController : Controller
{
    private readonly ExpenseService _expenses;
    private readonly OfficeService _offices;
    private readonly FleetService _fleet;
    private readonly CashBoxService _boxes;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly TripService _trips;

    public ExpensesController(ExpenseService expenses, OfficeService offices, FleetService fleet, CashBoxService boxes,
        CodeBus.Core.Data.CodeBusDbContext db, TripService trips)
    {
        _expenses = expenses; _offices = offices; _fleet = fleet; _boxes = boxes; _db = db; _trips = trips;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(int? officeId, string? category, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var actor2 = actor;
        var buses = await _fleet.ListBusesAsync(actor2, effectiveOffice, ct);
        ViewData["CashBoxList"] = (await _boxes.ListAsync(null, false, ct))
            .Where(b => actor.SeesAllOffices || actor.CanAccessOffice(b.Box.OfficeId)).ToList();

        return View(new ExpensesViewModel
        {
            Expenses = await _expenses.RecentAsync(200, effectiveOffice, category, ct),
            ByCategory = await _expenses.ByCategoryAsync(effectiveOffice, ct),
            Offices = await _offices.ListAsync(true, ct),
            Buses = buses,
            Drivers = await _db.Drivers.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.FullName).ToListAsync(ct),
            Workshops = await _db.MaintenanceTickets.AsNoTracking()
                .Where(t => t.Workshop != null && t.Workshop != "")
                .Select(t => t.Workshop!).Distinct().OrderBy(x => x).Take(50).ToListAsync(ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            CanAdd = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            Categories = ExpenseService.Categories,
            Category = category,
            // ربط المصروف بالرحلة (أمر المالك ٣٠ ديسمبر): رحلات اليوم والقريبة وآخر سبعة أيام،
            // فمصروف يُسجَّل صباح الغد عن رحلة أمس يجد رحلته. مقيّدة بمكتب المستخدم.
            Trips = await _trips.SearchAsync(new TripQuery { Take = 60, FromUtc = DateTime.UtcNow.AddDays(-7) }, actor, ct)
        });
    }

    /// <summary>إلغاء مصروف بقيد عكسي على حركة خزينته، بسبب مكتوب.</summary>
    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reverse(int id, string? reason, int? officeId, string? category, CancellationToken ct)
    {
        var result = await _expenses.ReverseAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُلغي المصروف #{id} بقيد عكسي على الخزينة. لم يُحذف أي سجل."
            : result.Error;
        return RedirectToAction(nameof(Index), new { officeId, category });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int? officeId, string? category, decimal amount, string? note, int? busId, int? cashBoxId,
        int? driverId, string? workshop, int? tripId, CancellationToken ct)
    {
        var result = await _expenses.AddAsync(User.ToActor(Machine.Describe(HttpContext)), officeId, category, amount, note, busId, cashBoxId, driverId, workshop, tripId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجل مصروف {result.Value!.Category} بمبلغ {Fmt.Money(result.Value!.Amount)} — مرجع {result.Value!.ReferenceNumber}."
            : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }
}
