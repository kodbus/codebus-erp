using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// متابعة العملاء (البند ٣٨): قائمة عملاء محتملين ومسجّلين بمراحل ومواعيد إجراء تالٍ،
/// مع تمييز المتأخر عن المستحق اليوم. لا تُحرّك مالًا ولا تُرحّل قيدًا.
/// </summary>
[Authorize]
[RequireCapability(Capability.ViewTrips)]
public class FollowUpsController : Controller
{
    private readonly FollowUpService _follow;
    private readonly CodeBusDbContext _db;

    public FollowUpsController(FollowUpService follow, CodeBusDbContext db)
    {
        _follow = follow;
        _db = db;
    }

    public async Task<IActionResult> Index(string? stage, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["Stage"] = string.IsNullOrWhiteSpace(stage) ? "all" : stage;
        ViewData["CanEdit"] = Permissions.Has(actor.Role, Capability.ViewTrips);
        // المندوبون: المستخدمون النشطون فقط، بلا حسابات المكاتب (اسمها يبدأ بـ «مكتب »)، وباسم واحد لكل مندوب.
        var staff = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.FullName)
            .Select(u => new FollowUpService.Assignee(u.Id, u.FullName))
            .ToListAsync(ct);
        ViewData["Users"] = staff
            .Where(a => !a.Name.TrimStart().StartsWith("مكتب "))
            .GroupBy(a => a.Name.Trim())
            .Select(g => g.First())
            .OrderBy(a => a.Name)
            .ToList();
        return View(await _follow.ListAsync(actor, stage, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string? name, string? phone, string? stage, string? nextAction,
        string? nextActionAt, string? note, int? assignedUserId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _follow.CreateAsync(actor, null, name, phone, stage, assignedUserId, nextAction, nextActionAt, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُضيفت متابعة «{result.Value!.Name}» في مرحلة {CustomerFollowUp.StageName(result.Value.Stage)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, string? stage, string? nextAction, string? nextActionAt,
        string? note, int? assignedUserId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _follow.UpdateAsync(actor, id, stage, nextAction, nextActionAt, note, assignedUserId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُدّثت متابعة «{result.Value!.Name}» — {CustomerFollowUp.StageName(result.Value.Stage)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
