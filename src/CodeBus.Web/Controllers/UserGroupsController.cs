using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// مجموعات المستخدمين بنطاق مكاتب (أمر المالك ٢٥ ديسمبر): مجموعة لها مكاتب، وأعضاؤها يعملون على مكاتبها فقط.
/// لا تغيير في صلاحيات الأدوار، ولا حذف — تعطيل فقط.
/// </summary>
[Authorize]
[RequireCapability(Capability.ManageUsers)]
public class UserGroupsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public UserGroupsController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record UserRow(int Id, string FullName, string UserName);

    private UserGroupService Svc() => new(_db, _audit, _clock);

    public async Task<IActionResult> Index(int? id, CancellationToken ct)
    {
        var groups = await Svc().ListAsync(ct);
        var selected = id ?? groups.FirstOrDefault()?.Id ?? 0;
        ViewData["Groups"] = groups;
        ViewData["SelectedId"] = selected;
        ViewData["Offices"] = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct));
        ViewData["GroupOffices"] = selected > 0 ? await Svc().GroupOfficesAsync(selected, ct) : Array.Empty<(int, string)>();
        ViewData["Members"] = selected > 0 ? await Svc().GroupMembersAsync(selected, ct) : Array.Empty<UserGroupService.Member>();
        ViewData["Users"] = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.Role != Role.Owner)
            .OrderBy(u => u.FullName)
            .Select(u => new UserRow(u.Id, u.FullName, u.UserName))
            .ToListAsync(ct);
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string? name, CancellationToken ct)
    {
        var result = await Svc().CreateAsync(User.ToActor(Machine.Describe(HttpContext)), name, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُنشئت المجموعة." : result.Error;
        return RedirectToAction(nameof(Index), result.Succeeded ? new { id = result.Value } : null);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetActive(int id, bool active, CancellationToken ct)
    {
        var result = await Svc().SetActiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (active ? "نُشّطت المجموعة." : "عُطّلت المجموعة — أعضاؤها رجعوا لسلوكهم السابق.")
            : result.Error;
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddOffice(int id, int officeId, CancellationToken ct)
    {
        var result = await Svc().AddOfficeAsync(User.ToActor(Machine.Describe(HttpContext)), id, officeId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُضيف المكتب للمجموعة." : result.Error;
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveOffice(int id, int officeId, CancellationToken ct)
    {
        var result = await Svc().RemoveOfficeAsync(User.ToActor(Machine.Describe(HttpContext)), id, officeId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُزيل المكتب من المجموعة." : result.Error;
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddUser(int id, int userId, CancellationToken ct)
    {
        var result = await Svc().AssignUserAsync(User.ToActor(Machine.Describe(HttpContext)), id, userId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُضيف المستخدم للمجموعة." : result.Error;
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveUser(int id, int userId, CancellationToken ct)
    {
        var result = await Svc().RemoveUserAsync(User.ToActor(Machine.Describe(HttpContext)), userId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُزيل المستخدم من المجموعة." : result.Error;
        return RedirectToAction(nameof(Index), new { id });
    }
}
