using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>موافقات الخصم فوق السقف: طلب · موافقة/رفض · سحب. لا يعتمد أحد طلبه.</summary>
[Authorize]
public class DiscountsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public DiscountsController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    private DiscountApprovalService Svc() => new(_db, _audit, _clock);

    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Index(string? tab, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var t = string.IsNullOrWhiteSpace(tab) ? "pending" : tab!;
        ViewData["Tab"] = t;
        ViewData["CanDecide"] = actor.Role is Role.Owner or Role.Manager or Role.Trainer;
        ViewData["Me"] = actor.UserId;
        ViewData["Pending"] = await Svc().PendingCountAsync(ct);
        return View(await Svc().ListAsync(t, actor.UserId, actor.SeesAllOffices, ct));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Request(int tripId, int seatNumber, string? passengerName, string? passengerPhone,
        decimal price, decimal discount, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message, _) = await Svc().RequestAsync(actor, tripId, seatNumber, passengerName, passengerPhone, price, discount, reason, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.CancelTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, string? decision, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().DecideAsync(actor, id, decision == "approve", note, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await Svc().WithdrawAsync(actor, id, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}
