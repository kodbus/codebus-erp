using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>شاشة المشرفين: إضافة وتعديل وإيقاف.</summary>
[Authorize]
public class SupervisorsController : Controller
{
    private readonly SupervisorService _supervisors;
    private readonly OfficeService _offices;

    public SupervisorsController(SupervisorService supervisors, OfficeService offices)
    {
        _supervisors = supervisors;
        _offices = offices;
    }

    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> Index(CancellationToken ct)
        => View(new Models.SupervisorsViewModel
        {
            Supervisors = await _supervisors.ListAsync(false, ct),
            Offices = await _offices.ListAsync(true, ct),
            CanManage = Permissions.Has(User.ToRole() ?? Role.BookingClerk, Capability.ManageUsers)
        });

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string fullName, string? phone, int? officeId, decimal pay, CancellationToken ct)
    {
        var result = await _supervisors.AddAsync(User.ToActor(Machine.Describe(HttpContext)), fullName, phone, officeId, pay, null, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? $"أُضيف المشرف {result.Value!.FullName}." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, string fullName, string? phone, int? officeId, decimal pay, CancellationToken ct)
    {
        var result = await _supervisors.UpdateAsync(User.ToActor(Machine.Describe(HttpContext)), id, fullName, phone, officeId, pay, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظت بيانات المشرف." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, bool active, CancellationToken ct)
    {
        var result = await _supervisors.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? (active ? "نُشّط المشرف." : "أُوقف المشرف.") : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
