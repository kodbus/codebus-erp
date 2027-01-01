using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// أمر المالك ١ يناير ٢٠٢٧: شاشة «بانتظار تأكيد الدفع».
/// كل تحويل أقرّ به العميل من رابط الدفع يظهر هنا، والموظف/المحاسب يؤكّده (فيُسجَّل السداد ويُثبَّت المبلغ)
/// أو يرفضه بسبب مكتوب. كل إجراء يُكتب في سجل التدقيق.
/// </summary>
[Authorize]
[RequireCapability(Capability.ViewTickets)]
public class PaymentsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PaymentsController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private PaymentLinkService Svc => new PaymentLinkService(_db, _clock, _audit);
    private Actor Me => User.ToActor(Machine.Describe(HttpContext));

    [HttpGet]
    public async Task<IActionResult> Pending(CancellationToken ct)
    {
        ViewData["Title"] = "بانتظار تأكيد الدفع";
        ViewData["Msg"] = TempData["PayMsg"] as string;
        ViewData["Err"] = TempData["PayErr"] as string;
        var list = await Svc.PendingAsync(ct);
        var actor = Me;
        ViewData["CanDecide"] = Permissions.Has(actor.Role, Capability.BookTicket)
            || Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        return View(list);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(int id, decimal? amount, CancellationToken ct)
    {
        var actor = Me;
        if (!(Permissions.Has(actor.Role, Capability.BookTicket) || Permissions.Has(actor.Role, Capability.AddTreasuryEntry)))
        {
            TempData["PayErr"] = "حسابك لا يملك صلاحية تأكيد التحويلات.";
            return RedirectToAction(nameof(Pending));
        }
        var r = await Svc.ConfirmAsync(actor, id, amount, ct);
        if (r.Succeeded) TempData["PayMsg"] = "تم تأكيد التحويل وتسجيل السداد على التذكرة.";
        else TempData["PayErr"] = r.Error;
        return RedirectToAction(nameof(Pending));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? reason, CancellationToken ct)
    {
        var actor = Me;
        if (!(Permissions.Has(actor.Role, Capability.BookTicket) || Permissions.Has(actor.Role, Capability.AddTreasuryEntry)))
        {
            TempData["PayErr"] = "حسابك لا يملك صلاحية رفض التحويلات.";
            return RedirectToAction(nameof(Pending));
        }
        var r = await Svc.RejectAsync(actor, id, reason, ct);
        if (r.Succeeded) TempData["PayMsg"] = "تم رفض التحويل بسبب مكتوب، والمبلغ يبقى مستحقًا على التذكرة.";
        else TempData["PayErr"] = r.Error;
        return RedirectToAction(nameof(Pending));
    }

    /// <summary>
    /// أمر المالك ١ يناير ٢٠٢٧ («ويكون أيضًا له صفحة وحده»): شاشة «روابط الدفع» بكل الروابط وحالتها،
    /// مع بحث وفلترة وإحصاء، وأزرار نسخ/فتح/واتساب ورابط لصفحة التذكرة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Links(string? q, int? officeId, string? status, int? days, CancellationToken ct)
    {
        ViewData["Title"] = "روابط الدفع";
        var svc = Svc;
        var rows = await svc.AllAsync(ct);
        var now = _clock.UtcNow;
        // ترتيب الحالة: المدفوع ثم المرفوض، ثم ما انتهى (تذكرة ملغاة أو رحلة مقفلة أو مهلة)، ثم بانتظار التأكيد، ثم لم يُدفع.
        var list = rows.Select(v => new PayLinkRow(v,
                v.Link.ConfirmedAtUtc is not null ? "paid"
                : v.Link.RejectedAtUtc is not null ? "rejected"
                : !v.Open ? "expired"
                : v.Link.ClaimedAtUtc is not null ? "pending"
                : "unpaid")).ToList();

        var f = (status ?? "all").Trim();
        if (f != "all") list = list.Where(x => x.Status == f).ToList();
        if (officeId is int oid) list = list.Where(x => x.View.Link.OfficeId == oid || x.View.Ticket.OfficeId == oid).ToList();
        if (days is int d && d > 0)
        {
            var from = now.AddDays(-d);
            list = list.Where(x => x.View.Link.CreatedAtUtc >= from).ToList();
        }
        var term = (q ?? "").Trim();
        if (term.Length > 0)
        {
            list = list.Where(x => x.View.Ticket.TicketNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (x.View.Ticket.PassengerPhone ?? "").Contains(term)
                || x.View.Ticket.PassengerName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        ViewData["Q"] = term; ViewData["OfficeId"] = officeId; ViewData["Status"] = f; ViewData["Days"] = days ?? 0;
        ViewData["Offices"] = await _db.Offices.AsNoTracking().OrderBy(o => o.Name).Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        ViewData["NewLinkToken"] = TempData["NewLinkToken"] as string;
        ViewData["PayMsg"] = TempData["PayMsg"] as string;
        ViewData["PayErr"] = TempData["PayErr"] as string;
        ViewData["IsOwner"] = Me.Role == Role.Owner;
        ViewData["Stats"] = new
        {
            Total = list.Count,
            Paid = list.Count(x => x.Status == "paid"),
            Pending = list.Count(x => x.Status == "pending"),
            WaitingAmount = list.Where(x => x.Status == "pending").Sum(x => x.View.Due)
        };
        return View(list);
    }

    /// <summary>
    /// أمر المالك ١:٣٠ — نموذج سريع: رابط دفع حر بلا تذكرة (أو مربوط بتذكرة إن أُدخل رقمها).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateFree(string? name, string? wallet, decimal amount, int? officeId, string? ticketNumber, CancellationToken ct)
    {
        int? ticketId = null;
        var tn = (ticketNumber ?? "").Trim();
        if (tn.Length > 0)
        {
            var t = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(x => x.TicketNumber == tn, ct);
            if (t is null)
            {
                TempData["PayErr"] = $"لا توجد تذكرة برقم {tn} — يُنشأ الرابط بلا تذكرة أو صحّح الرقم.";
                return RedirectToAction(nameof(Links));
            }
            ticketId = t.Id;
        }
        var r = await Svc.CreateFreeAsync(Me, officeId, name, wallet, amount, ticketId, ct);
        if (!r.Succeeded)
        {
            TempData["PayErr"] = r.Error;
            return RedirectToAction(nameof(Links));
        }
        TempData["PayMsg"] = $"أُنشئ رابط دفع ({r.Value!.Code}) بمبلغ {CodeBus.Core.Services.Fmt.Money(r.Value!.Amount)}.";
        TempData["NewLinkToken"] = r.Value!.Token;
        return RedirectToAction(nameof(Links));
    }

    /// <summary>حفظ رقم محفظة/إنستاباي العميل على رابط (أمر المالك ١ يناير ١٢:٤٠).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetCustomer(int id, string? wallet, string? insta, string? name, CancellationToken ct)
    {
        var r = await Svc.SetCustomerNumbersAsync(Me, id, wallet, insta, name, ct);
        TempData[r.Succeeded ? "PayMsg" : "PayErr"] = r.Succeeded ? "حُفظت أرقام العميل." : r.Error;
        return RedirectToAction(nameof(Links));
    }

    /// <summary>حفظ أرقام العميل من شاشة التذكرة نفسها (أمر المالك ١٢:٤٠: «وفي شاشة التذكرة»).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetCustomerForTicket(int ticketId, string? wallet, string? insta, string? name, CancellationToken ct)
    {
        var link = await _db.PaymentLinks.AsNoTracking()
            .Where(l => l.TicketId == ticketId).OrderByDescending(l => l.Id).FirstOrDefaultAsync(ct);
        if (link is null)
        {
            TempData["Error"] = "لا يوجد رابط دفع على هذه التذكرة بعد — أنشئ الرابط أولًا.";
            return RedirectToAction("View", "Tickets", new { id = ticketId });
        }
        var r = await Svc.SetCustomerNumbersAsync(Me, link.Id, wallet, insta, name, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "حُفظت أرقام العميل على رابط التذكرة." : r.Error;
        return RedirectToAction("View", "Tickets", new { id = ticketId });
    }

    /// <summary>حذف/إلغاء رابط دفع — للمالك وحده (حجب في الخادم).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, string? reason, CancellationToken ct)
    {
        var actor = Me;
        if (actor.Role is not (Role.Owner or Role.Trainer))
            return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح", message = "حذف روابط الدفع للمالك وحده." });
        var r = await Svc.DeleteAsync(actor, id, reason, ct);
        TempData[r.Succeeded ? "PayMsg" : "PayErr"] = r.Succeeded ? "أُلغي الرابط وأُوقف عمله، وسُجّل في التدقيق." : r.Error;
        return RedirectToAction(nameof(Links));
    }

    /// <summary>عرض صورة/ملف الإثبات للموظف المسجّل فقط — الملفات ليست تحت wwwroot.</summary>
    [HttpGet]
    public async Task<IActionResult> Proof(int id, [FromServices] IWebHostEnvironment env, CancellationToken ct)
    {
        var link = await _db.PaymentLinks.FindAsync(new object[] { id }, ct);
        if (link is null || string.IsNullOrWhiteSpace(link.ProofPath)) return NotFound();
        var name = Path.GetFileName(link.ProofPath);
        var dir = Path.Combine(env.ContentRootPath ?? AppContext.BaseDirectory, "App_Data", "payment-proofs");
        var full = Path.Combine(dir, name);
        if (!System.IO.File.Exists(full)) return NotFound();
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var mime = ext switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".heic" => "image/heic",
            _ => "image/jpeg"
        };
        return PhysicalFile(full, mime);
    }
}

/// <summary>صف في شاشة «روابط الدفع»: الرابط وحالته المحسوبة.</summary>
public sealed record PayLinkRow(CodeBus.Core.Services.PaymentLinkView View, string Status)
{
    public string StatusAr => Status switch
    {
        "paid" => "مدفوع",
        "pending" => "بانتظار التأكيد",
        "rejected" => "مرفوض",
        "expired" => "منتهٍ/ملغى",
        _ => "لم يُدفع"
    };
    public string Badge => Status switch
    {
        "paid" => "badge-green",
        "pending" => "badge-warn",
        "rejected" => "badge-red",
        "expired" => "badge-red",
        _ => "badge"
    };
}
