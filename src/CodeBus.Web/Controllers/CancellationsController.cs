using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>طلبات إلغاء الحجز المدفوع (أمر المالك ٢٤ ديسمبر) — تعمل عند تشغيل مفتاح «الإلغاء المدفوع يحتاج موافقة».</summary>
[Authorize]
public class CancellationsController : Controller
{
    private readonly CancellationService _cancellations;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public CancellationsController(CancellationService cancellations, SettingsService settings,
        CodeBus.Core.Data.CodeBusDbContext db)
    {
        _cancellations = cancellations;
        _settings = settings;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? tab, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (counters, rows) = await _cancellations.ListAsync(actor, string.IsNullOrWhiteSpace(tab) ? "approval" : tab!, ct);
        return View(new CancellationsViewModel
        {
            Tab = string.IsNullOrWhiteSpace(tab) ? "approval" : tab!,
            Counters = counters,
            Rows = rows,
            NeedsApproval = await _cancellations.NeedsApprovalAsync(ct),
            CanManage = Permissions.Has(actor.Role, Capability.ManageUsers),
            Employees = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct)
        });
    }

    /// <summary>أرقام الإلغاء قبل التأكيد: المدفوع ونسبة الشريحة والرسم والمرتجع — برقم لا بكلام.</summary>
    [RequireCapability(Capability.CancelTicket)]
    [HttpGet]
    public async Task<IActionResult> Quote(int ticketId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _cancellations.QuoteAsync(actor, ticketId, ct);
        if (!result.Succeeded || result.Value is null)
            return Json(new { ok = false, error = result.Error });
        var q = result.Value;
        return Json(new
        {
            ok = true,
            paid = q.Paid,
            feePercent = q.FeePercent,
            fee = q.Fee,
            refund = q.Refund,
            hours = Math.Round(q.HoursBefore, 1),
            departed = q.DepartureAtUtc is DateTime d && d <= DateTime.UtcNow,
            tiers = q.Tiers.OrderByDescending(t => t.Hours).Select(t => new { hours = t.Hours, percent = t.Percent })
        });
    }

    /// <summary>تشغيل/إطفاء مفتاح «الإلغاء المدفوع يحتاج موافقة» (المالك فقط).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleFlag(string? value, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
        {
            TempData["Error"] = "المفتاح من صلاحية المالك فقط.";
            return RedirectToAction(nameof(Index));
        }
        var on = value == "1";
        await _settings.SetAsync(CancellationService.NeedsApprovalKey, on ? "1" : "0", ct);
        TempData["Success"] = on
            ? "شُغّل مفتاح «الإلغاء المدفوع يحتاج موافقة»: كل إلغاء لمدفوع يمر بطلب وموافقة ثم صرف."
            : "أُطفئ المفتاح: الإلغاء المدفوع يعمل مباشرة كما كان.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateRoute(int id, decimal? amount, string? method, int? employeeId, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _cancellations.UpdateRouteAsync(actor, id, amount, method, employeeId, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "عُدّل مسار الصرف قبل الموافقة."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(int id, string? decision, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var approve = string.Equals(decision, "approve", StringComparison.OrdinalIgnoreCase);
        var result = await _cancellations.DecideAsync(actor, id, approve, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (approve ? "اعتُمد الإلغاء، وصار بانتظار الصرف." : "رُفض طلب الإلغاء، والتذكرة كما هي.")
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Pay(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _cancellations.PayAsync(actor, id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"صُرف المرتجع وأُلغيت التذكرة {result.Value!.TicketNumber}."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "payout" });
    }
}
