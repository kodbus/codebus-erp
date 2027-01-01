using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>وحدة الموافقات (أمر المالك ٢٤ ديسمبر): طلبات الصرف وتسوية العهدة بموافقات ١/٣/٥.</summary>
[Authorize]
public class ApprovalsController : Controller
{
    private readonly ApprovalService _approvals;
    private readonly OfficeService _offices;

    public ApprovalsController(ApprovalService approvals, OfficeService offices)
    {
        _approvals = approvals;
        _offices = offices;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? tab, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (counters, rows) = await _approvals.ListAsync(actor, string.IsNullOrWhiteSpace(tab) ? "all" : tab!, ct);
        return View(new CodeBus.Web.Models.ApprovalsViewModel
        {
            Tab = string.IsNullOrWhiteSpace(tab) ? "all" : tab!,
            Counters = counters,
            Rows = rows,
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = actor.OfficeId,
            CanApprove = ApprovalService.CanApprove(actor.Role)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string? kind, string? title, decimal amount, int officeId, string? note, int levels, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _approvals.CreateAsync(actor, kind ?? ApprovalService.Disbursement, title, amount, officeId, note, levels, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل الطلب {result.Value!.Reference} وهو معلّق بلا أثر مالي حتى تكتمل {result.Value.RequiredLevels} موافقة."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "mine" });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, string? decision, string? note, string? tab, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var approve = string.Equals(decision, "approve", StringComparison.OrdinalIgnoreCase);
        var result = await _approvals.DecideAsync(actor, id, approve, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (result.Value!.Status == "approved"
                ? $"اعتُمد الطلب {result.Value.Reference} ورُحّل إلى الخزينة واليومية."
                : $"سُجّلت موافقتك على {result.Value.Reference} — {result.Value.ApprovalsCount}/{result.Value.RequiredLevels}، والمستند ما زال معلّقًا.")
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = string.IsNullOrWhiteSpace(tab) ? "awaiting" : tab });
    }
}
