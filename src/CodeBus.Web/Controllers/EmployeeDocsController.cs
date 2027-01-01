using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٤: مستندات الموظفين وعقودهم — سجل بالصلاحية، ولا حذف.</summary>
[Authorize]
[RequireCapability(Capability.ManageUsers)]
public class EmployeeDocsController : Controller
{
    private readonly EmployeeDocService _docs;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public EmployeeDocsController(EmployeeDocService docs, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _docs = docs; _db = db;
    }

    public async Task<IActionResult> Index(int? employeeId, bool inactive, CancellationToken ct)
    {
        ViewData["Docs"] = await _docs.ListAsync(employeeId, inactive, ct);
        ViewData["Employees"] = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        ViewData["Kinds"] = EmployeeDocService.Kinds;
        ViewData["EmployeeId"] = employeeId ?? 0;
        ViewData["Inactive"] = inactive;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, int employeeId, string? kind, string? title, string? number,
        string? issuedOn, string? expiresOn, string? note, CancellationToken ct)
    {
        var r = await _docs.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, employeeId, kind, title, number, issuedOn, expiresOn, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (id > 0 ? "حُفظ تعديل المستند." : "أُضيف المستند إلى ملف الموظف.") : r.Error;
        return RedirectToAction(nameof(Index), new { employeeId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, int? employeeId, CancellationToken ct)
    {
        var r = await _docs.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value!.IsActive ? "أُعيد تفعيل المستند." : "أُوقف المستند، وبقي في السجل.") : r.Error;
        return RedirectToAction(nameof(Index), new { employeeId });
    }
}
