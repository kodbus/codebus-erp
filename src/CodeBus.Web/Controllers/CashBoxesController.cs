using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>الخزائن المتعددة داخل المكتب: إضافة، تعديل اسم، تعطيل، وتحويل بين خزنتين.</summary>
[Authorize]
public class CashBoxesController : Controller
{
    private readonly CashBoxService _boxes;
    private readonly OfficeService _offices;
    private readonly CodeBusDbContext _db;

    public CashBoxesController(CashBoxService boxes, OfficeService offices, CodeBusDbContext db)
    {
        _boxes = boxes;
        _offices = offices;
        _db = db;
    }

    public async Task<IActionResult> Index(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var offices = await _offices.ListAsync(false, ct);
        var visible = actor.SeesAllOffices ? offices : offices.Where(o => actor.CanAccessOffice(o.Id)).ToList();
        var effective = actor.SeesAllOffices ? officeId : actor.OfficeId;
        ViewData["Offices"] = visible;
        ViewData["OfficeId"] = effective;
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageOffices);
        ViewData["CanTransfer"] = Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        ViewData["Accounts"] = await _db.Accounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
        return View(await _boxes.ListAsync(effective, true, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int officeId, string name, decimal openingBalance, string? accountCode, CancellationToken ct)
    {
        var result = await _boxes.CreateAsync(User.ToActor(Machine.Describe(HttpContext)), officeId, name, openingBalance, accountCode, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? $"تم إنشاء خزنة {result.Value!.Name}." : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rename(int id, string name, int? officeId, CancellationToken ct)
    {
        var result = await _boxes.RenameAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تعديل اسم الخزنة." : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(int id, bool active, int? officeId, CancellationToken ct)
    {
        var result = await _boxes.SetActiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? (active ? "تم تنشيط الخزنة." : "تم تعطيل الخزنة (لا حذف).") : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int fromBoxId, int toBoxId, decimal cash, decimal wallet, decimal insta, string? note, int? officeId, CancellationToken ct)
    {
        var result = await _boxes.TransferAsync(User.ToActor(Machine.Describe(HttpContext)), fromBoxId, toBoxId, cash, wallet, insta, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? $"تم تحويل {Fmt.Money(cash + wallet + insta)} بين الخزنتين." : result.Error;
        return RedirectToAction(nameof(Index), new { officeId });
    }
}
