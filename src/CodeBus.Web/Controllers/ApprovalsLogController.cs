using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// سجل الموافقات الموحّد: كل موافقة في النظام — طلبات الصرف والعهد وموافقات الخصم — في جدول واحد،
/// مع العملية التي فُتحت بسببها ومَن طلب ومَن قرّر. قراءة فقط.
/// </summary>
[Authorize]
public class ApprovalsLogController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public ApprovalsLogController(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record Entry(string Kind, string Title, decimal Amount, string Requester, string Status,
        string StatusLabel, DateTime AtUtc, string? Decider, DateTime? DecidedAtUtc, string? Note, string Link, string? Reference);

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(string? kind, string? status, CancellationToken ct)
    {
        var rows = new List<Entry>();

        var approvals = await _db.ApprovalRequests.AsNoTracking().OrderByDescending(a => a.Id).Take(300).ToListAsync(ct);
        foreach (var a in approvals)
        {
            rows.Add(new Entry(
                a.Kind == "custody" ? "تسوية عهدة" : "طلب صرف",
                a.Title, a.Amount, a.RequestedByName, a.Status,
                a.Status == "approved" ? "معتمد" : a.Status == "rejected" ? "مرفوض" : a.Status == "cancelled" ? "ملغى" : "معلّق",
                a.RequestedAtUtc, null, a.PostedAtUtc, a.DecisionNote,
                "/Approvals", a.Reference));
        }

        var discounts = await _db.DiscountApprovals.AsNoTracking().OrderByDescending(d => d.Id).Take(300).ToListAsync(ct);
        foreach (var d in discounts)
        {
            rows.Add(new Entry(
                "خصم فوق السقف",
                $"رحلة {d.TripCode} · مقعد {d.SeatNumber} · {d.PassengerName}",
                d.DiscountAmount, d.RequestedByName, d.Status,
                DiscountApproval.StatusName(d.Status),
                d.RequestedAtUtc, d.DecidedByName, d.DecidedAtUtc, d.DecisionNote,
                "/Discounts", d.TicketId is int tid ? $"تذكرة #{tid}" : null));
        }

        var cancellations = await _db.CancellationRequests.AsNoTracking().OrderByDescending(c => c.Id).Take(300).ToListAsync(ct);
        foreach (var c in cancellations)
        {
            rows.Add(new Entry(
                "إلغاء حجز مدفوع",
                $"تذكرة {c.TicketNumber} — {CancellationService.PayoutName(c.PayoutMethod)}",
                c.Amount, c.RequestedByName, c.Status,
                CancellationService.StatusName(c.Status),
                c.RequestedAtUtc, c.ApproverName, c.ApprovedAtUtc, c.DecisionNote,
                "/Cancellations", c.Reference));
        }

        var recon = await _db.ReconSettlements.AsNoTracking().OrderByDescending(r => r.Id).Take(300).ToListAsync(ct);
        foreach (var r in recon)
        {
            rows.Add(new Entry(
                "تسوية مطابقة",
                $"{r.OfficeName} — مدين {r.DebitAccount} / دائن {r.CreditAccount} — {r.Reason}",
                r.Amount, r.RequestedByName, r.Status,
                ReconSettlementService.StatusName(r.Status),
                r.RequestedAtUtc, r.DecidedByName, r.DecidedAtUtc, r.DecisionNote,
                "/Accounting/Recon", r.Reference));
        }

        var seats = await _db.SeatDelegations.AsNoTracking().OrderByDescending(d => d.Id).Take(300).ToListAsync(ct);
        foreach (var d in seats)
        {
            rows.Add(new Entry(
                "فتح مقعد لمكتب",
                $"كرسي {d.SeatNumber} — من {d.FromOfficeName} إلى {d.ToOfficeName}",
                0m, d.OpenedByName, d.Status,
                SeatMarketService.StatusName(d.Status),
                d.OpenedAtUtc, d.ReturnedByName, d.ReturnedAtUtc, d.Note,
                "/Trips/Details/" + d.TripId, d.Reference));
        }

        var k = (kind ?? "").Trim();
        var st = (status ?? "").Trim();
        if (k.Length > 0) rows = rows.Where(r => r.Kind == k).ToList();
        if (st.Length > 0) rows = rows.Where(r => r.Status == st).ToList();

        ViewData["Kind"] = k;
        ViewData["Status"] = st;
        ViewData["Kinds"] = new[] { "طلب صرف", "تسوية عهدة", "خصم فوق السقف", "إلغاء حجز مدفوع", "تسوية مطابقة", "فتح مقعد لمكتب" };
        return View(rows.OrderByDescending(r => r.AtUtc).ToList());
    }
}
