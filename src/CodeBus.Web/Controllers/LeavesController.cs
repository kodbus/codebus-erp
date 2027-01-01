using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// الإجازات والطلبات (أمر main ٢٥ ديسمبر): طلب برقم مستند، وسلسلة موافقات مدير المكتب ثم المالك،
/// ورفض أو اعتماد بسطر تدقيق. لا حذف.
/// </summary>
[Authorize]
public class LeavesController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public LeavesController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    { _db = db; _audit = audit; _clock = clock; }

    private LeaveService Svc() => new(_db, _clock, _audit);

    public async Task<IActionResult> Index(string? status, CancellationToken ct)
    {
        await Svc().EnsureTablesAsync(ct);
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var employees = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        if (scope is int oid) employees = employees.Where(e => e.OfficeId == oid).ToList();
        ViewData["Employees"] = employees;
        ViewData["Status"] = status;
        ViewData["CanDecide"] = actor.Role is Role.Owner or Role.Manager or Role.Trainer;
        ViewData["IsOwner"] = actor.Role == Role.Owner;
        return View(await Svc().ListAsync(scope, status, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int employeeId, string? kind, string from, string to, string? reason,
        CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!DateTime.TryParse(from, out var f)) f = Fmt.ToCairo(_clock.UtcNow);
        if (!DateTime.TryParse(to, out var t)) t = f;
        var r = await Svc().CreateAsync(actor, employeeId, kind, Fmt.FromCairo(f), Fmt.FromCairo(t), reason, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"سُجّل طلب الإجازة {r.Value!.Number} ({r.Value!.Days} يومًا) — بانتظار موافقة المدير."
            : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, bool approve, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await Svc().DecideAsync(actor, id, approve, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"حالة الطلب الآن: {LeaveStatusNames.Of(r.Value!.Status)}."
            : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
