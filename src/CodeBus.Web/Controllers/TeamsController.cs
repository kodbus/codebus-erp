using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٣: فرق الموظفين — كل فريق باسمه ومديره، ويُلحق به الموظفون. تجميع إداري فقط.</summary>
[Authorize]
[RequireCapability(Capability.ViewAdmin)]
public class TeamsController : Controller
{
    private readonly TeamService _teams;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public TeamsController(TeamService teams, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _teams = teams;
        _db = db;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Teams"] = await _teams.ListAsync(ct);
        ViewData["Employees"] = await _db.Employees.AsNoTracking().Where(e => e.IsActive)
            .OrderBy(e => e.FullName).ToListAsync(ct);
        ViewData["TeamOf"] = (await _db.Employees.AsNoTracking().Where(e => e.IsActive)
            .Select(e => new { e.Id, e.TeamId }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => x.TeamId);
        return View();
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string? name, int? managerEmployeeId, string? note, CancellationToken ct)
    {
        var result = await _teams.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, managerEmployeeId, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (id > 0 ? "حُفظ تعديل الفريق." : "أُنشئ الفريق.") : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(int employeeId, int? teamId, CancellationToken ct)
    {
        var result = await _teams.AssignAsync(User.ToActor(Machine.Describe(HttpContext)), employeeId, teamId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (teamId is > 0 ? "أُلحق الموظف بالفريق." : "أُخرج الموظف من الفريق.") : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
