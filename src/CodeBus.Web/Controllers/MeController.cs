using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>بوابة الموظف الذاتية (أمر المالك ٢٤ ديسمبر): يومي · طلباتي · مرتبي · حضوري + تسجيل الحضور.</summary>
[Authorize]
public class MeController : Controller
{
    private readonly EmployeePortalService _portal;
    private readonly ApprovalService _approvals;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public MeController(EmployeePortalService portal, ApprovalService approvals,
        CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _portal = portal;
        _approvals = approvals;
        _db = db;
        _clock = clock;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? tab, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var data = await _portal.LoadAsync(actor, ct);
        var (_, myRequests) = await _approvals.ListAsync(actor, "mine", ct);
        // البند ٦٨: رحلاتي اليوم وتذاكري ومهامي.
        ViewData["MyDay"] = await new MyDayService(_db, _clock).BuildAsync(actor.UserId, ct);

        // «حقوقي» و«خصمي ومكافآتي» (أمر المالك ٢٨ ديسمبر): كل رقم من سجلاته هو، ولا يُخترع رصيد إجازات.
        if (data.Employee is { } emp)
        {
            var yearStart = new DateTime(Fmt.ToCairo(_clock.UtcNow).Year, 1, 1);
            var leaves = await _db.LeaveRequests.AsNoTracking()
                .Where(l => l.EmployeeId == emp.Id && l.FromUtc >= yearStart)
                .OrderByDescending(l => l.Id).Take(20).ToListAsync(ct);
            ViewData["LeaveApprovedDays"] = leaves.Where(l => l.Status == LeaveStatus.Approved).Sum(l => l.Days);
            ViewData["LeavePendingCount"] = leaves.Count(l => l.Status == LeaveStatus.Pending);
            ViewData["LeaveRecent"] = leaves.Take(5).ToList();
            ViewData["MyBonuses"] = await _db.EmployeeBonuses.AsNoTracking()
                .Where(b => b.EmployeeId == emp.Id)
                .OrderByDescending(b => b.Id).Take(10).ToListAsync(ct);
        }
        return View(new EmployeePortalViewModel
        {
            Tab = string.IsNullOrWhiteSpace(tab) ? "today" : tab!,
            Data = data,
            MyRequests = myRequests
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckIn(CancellationToken ct)
    {
        var result = await _portal.CheckInAsync(User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل حضورك {Fmt.DateTime12(result.Value!.CheckInAtUtc!.Value)} — تأخير {result.Value.LateMinutes} دقيقة."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckOut(CancellationToken ct)
    {
        var result = await _portal.CheckOutAsync(User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل انصرافك {Fmt.DateTime12(result.Value!.CheckOutAtUtc!.Value)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
