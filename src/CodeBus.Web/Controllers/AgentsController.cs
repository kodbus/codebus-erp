using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>وكلاء الحجز بالعمولة: السجل، نسبة التذاكر، وتسوية العمولة وصرفها.</summary>
[Authorize]
[RequireCapability(Capability.ManageUsers)]
public class AgentsController : Controller
{
    private readonly AgentService _agents;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public AgentsController(AgentService agents, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _agents = agents; _db = db; _clock = clock;
    }

    public async Task<IActionResult> Index(string? from, string? to, int? agentId, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var f = string.IsNullOrWhiteSpace(from) ? new DateTime(today.Year, today.Month, 1).ToString("yyyy-MM-dd") : from!;
        var t = string.IsNullOrWhiteSpace(to) ? today.ToString("yyyy-MM-dd") : to!;
        ViewData["Agents"] = await _agents.ListAsync(ct);
        ViewData["Settlements"] = await _agents.SettlementsAsync(ct);
        ViewData["Tickets"] = await _agents.UnattributedAsync(f, t, ct);
        ViewData["From"] = f;
        ViewData["To"] = t;
        ViewData["Offices"] = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        ViewData["AgentId"] = agentId ?? 0;
        ViewData["Preview"] = agentId is > 0 ? await _agents.PreviewAsync(agentId.Value, f, t, ct) : null;
        return View();
    }

    /// <summary>البند ١٥ (أمر المالك ٣٠ ديسمبر): محفظة الوكيل — الرصيد وحركاته، إيداع وسحب/تسوية.</summary>
    public async Task<IActionResult> Wallet(int id, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.AgentWalletService(_db, _clock, new CodeBus.Core.Services.AuditService(_db, _clock));
        var view = await svc.ViewAsync(id, ct);
        if (view is null) return NotFound();
        return View(view);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WalletDeposit(int id, decimal amount, string? note, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.AgentWalletService(_db, _clock, new CodeBus.Core.Services.AuditService(_db, _clock));
        var r = await svc.DepositAsync(User.ToActor(Machine.Describe(HttpContext)), id, amount, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"دخل الإيداع الخزينة باسم «إيداع وكيل» — رصيد الوكيل الآن {Fmt.Money(r.Value)}."
            : r.Error;
        return RedirectToAction(nameof(Wallet), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WalletWithdraw(int id, decimal amount, string? kind, string? note, CancellationToken ct)
    {
        var svc = new CodeBus.Core.Services.AgentWalletService(_db, _clock, new CodeBus.Core.Services.AuditService(_db, _clock));
        var r = await svc.WithdrawAsync(User.ToActor(Machine.Describe(HttpContext)), id, amount, kind ?? "withdraw", note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"خرج المبلغ من الخزينة — الرصيد المتبقي {Fmt.Money(r.Value)}."
            : r.Error;
        return RedirectToAction(nameof(Wallet), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string? name, string? phone, decimal perTicket, int? officeId, string? note, decimal? creditLimit, CancellationToken ct)
    {
        var r = await _agents.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, phone, perTicket, officeId, note, creditLimit, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (id > 0 ? "حُفظ تعديل الوكيل." : "أُضيف الوكيل.") : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var r = await _agents.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value!.IsActive ? "أُعيد تفعيل الوكيل." : "أُوقف الوكيل.") : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Attribute(int agentId, int[]? ticketIds, string? from, string? to, CancellationToken ct)
    {
        var r = await _agents.AttributeAsync(User.ToActor(Machine.Describe(HttpContext)), agentId, ticketIds ?? Array.Empty<int>(), ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"نُسبت {r.Value} تذكرة إلى الوكيل." : r.Error;
        return RedirectToAction(nameof(Index), new { from, to, agentId });
    }

    /// <summary>كشف حساب الوكيل: مبيعاته ومحصّله ومستحقه وعمولته وحدّ ائتمانه (أمر المالك ٣٠ ديسمبر).</summary>
    [RequireCapability(Capability.ViewTickets)]
    [HttpGet]
    public async Task<IActionResult> Statement(int id, string? from, string? to, CancellationToken ct)
    {
        var st = await _agents.StatementAsync(id, from, to, ct);
        if (st is null) return NotFound();
        ViewData["From"] = from;
        ViewData["To"] = to;
        return View(st);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settle(int agentId, string? from, string? to, string? note, CancellationToken ct)
    {
        var r = await _agents.SettleAsync(User.ToActor(Machine.Describe(HttpContext)), agentId, from, to, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"أُنشئت تسوية عمولة (مسودة): {r.Value!.TicketsCount} تذكرة × {Fmt.Money(r.Value.CommissionPerTicket)} = {Fmt.Money(r.Value.TotalCommission)}"
            : r.Error;
        return RedirectToAction(nameof(Index), new { from, to, agentId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, bool paidNow, CancellationToken ct)
    {
        var r = await _agents.ApproveAsync(User.ToActor(Machine.Describe(HttpContext)), id, paidNow, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (paidNow ? $"اعتُمدت التسوية وصُرفت: {Fmt.Money(r.Value)}" : $"اعتُمدت التسوية بلا صرف: {Fmt.Money(r.Value)}")
            : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
