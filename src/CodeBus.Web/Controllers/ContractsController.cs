using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// عقود نقل الشركات (أمر المالك ٢٥ ديسمبر): عقد بسعر مقعد متفق، وتحميل تذاكر الشركة عليه بدل النقد،
/// وكشف حساب بالتحميلات. لا حذف — تعطيل فقط.
/// </summary>
[Authorize]
[RequireCapability(Capability.BookTicket)]
public class ContractsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public ContractsController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    private CompanyContractService Svc() => new(_db, _audit, _clock);

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var scope = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var list = await Svc().ListAsync(scope, ct);
        ViewData["Lines"] = await _db.Trips.AsNoTracking().Select(t => t.LineName).Distinct().OrderBy(x => x).Take(200).ToListAsync(ct);
        return View(list);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string? companyName, string? taxNumber, string? contactName,
        string? contactPhone, string? lineName, decimal seatPrice, decimal monthlyCreditLimit,
        string? startDate, string? endDate, string? note, CancellationToken ct)
    {
        var result = await Svc().CreateAsync(User.ToActor(Machine.Describe(HttpContext)), companyName, taxNumber,
            contactName, contactPhone, lineName, seatPrice, monthlyCreditLimit, startDate, endDate, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُنشئ العقد {result.Value!.Code} لشركة {result.Value.CompanyName}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetActive(int id, bool active, CancellationToken ct)
    {
        var result = await Svc().SetActiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (active ? "نُشّط العقد." : "عُطّل العقد — لا تُحمَّل عليه تذاكر جديدة.")
            : result.Error;
        return RedirectToAction(nameof(Statement), new { id });
    }

    public async Task<IActionResult> Statement(int id, CancellationToken ct)
    {
        var contract = await Svc().FindAsync(id, ct);
        if (contract is null) return NotFound();
        var rows = await Svc().StatementAsync(id, ct);
        ViewData["Total"] = rows.Where(r => !r.Reversed).Sum(r => r.Amount);
        ViewData["Count"] = rows.Count(r => !r.Reversed);
        return View(contract is null ? null : (contract, rows));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Charge(int id, string? ticketNumber, string? note, CancellationToken ct)
    {
        var number = (ticketNumber ?? "").Trim();
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.TicketNumber == number, ct);
        if (ticket is null)
        {
            TempData["Error"] = "لا توجد تذكرة بهذا الرقم.";
            return RedirectToAction(nameof(Statement), new { id });
        }
        var result = await Svc().ChargeAsync(User.ToActor(Machine.Describe(HttpContext)), id, ticket.Id, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُمّلت التذكرة {ticket.TicketNumber} على العقد بمبلغ {Fmt.Money(result.Value!.Amount)}."
            : result.Error;
        return RedirectToAction(nameof(Statement), new { id });
    }
}
