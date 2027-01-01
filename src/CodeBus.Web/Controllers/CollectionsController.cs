using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>التحصيل من الموظفين: كل تحصيل يدخل خزينة مكتب الموظف بحركة مسجّلة.</summary>
[Authorize]
public class CollectionsController : Controller
{
    private readonly CollectionService _collections;
    private readonly OfficeService _offices;

    public CollectionsController(CollectionService collections, OfficeService offices)
    {
        _collections = collections;
        _offices = offices;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;

        var summary = await _collections.SummaryAsync(effectiveOffice, ct);
        var recent = await _collections.RecentAsync(200, effectiveOffice, ct);

        return View(new CollectionsViewModel
        {
            Summary = summary,
            Recent = recent,
            Employees = await _collections.ListEmployeesAsync(effectiveOffice, true, ct),
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanChooseOffice = actor.SeesAllOffices,
            CanCollect = Permissions.Has(actor.Role, Capability.AddTreasuryEntry),
            CanManageEmployees = Permissions.Has(actor.Role, Capability.ManageUsers),
            TotalCollected = recent.Sum(r => r.Amount),
            Count = recent.Count
        });
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Collect(int employeeId, decimal amount, string? method, string? note, int? officeId, CancellationToken ct)
    {
        var result = await _collections.CollectAsync(
            User.ToActor(Machine.Describe(HttpContext)), employeeId, amount, method, note, officeId, ct);

        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم تسجيل تحصيل {Fmt.Money(result.Value!.Amount)} — مرجع {result.Value!.ReferenceNumber}."
            : result.Error;

        return RedirectToAction(nameof(Index), new { officeId });
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddEmployee(string fullName, string? job, int? officeId, decimal salary, string? phone, string? pin, CancellationToken ct)
    {
        var result = await _collections.AddEmployeeAsync(
            User.ToActor(Machine.Describe(HttpContext)), fullName, job, officeId, salary, phone, pin, null, 0m, ct);

        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُضيف الموظف {result.Value!.FullName}."
            : result.Error;

        return RedirectToAction(nameof(Index));
    }
}
