using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// شاشة تأكيد الحجوزات الإلكترونية (قرار المالك ٣١ ديسمبر): المدير أو مشرف الرحلة يرى البطاقة كاملة
/// (المبلغ، رقم العملية، الاسم، الهاتف، المقعد) ويؤكد بضغطة أو يرفض بسبب مكتوب.
/// رقم العملية للتدقيق فقط — التحقق بعين الموظف في محفظته، والبرنامج يسجّل من أكّد ومتى.
/// </summary>
[Authorize]
public class OnlineBookingsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly OnlineBookingService _online;

    public OnlineBookingsController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
        _online = new OnlineBookingService(db, new HoldService(db, audit, clock),
            new BookingService(db, clock, audit), audit, clock);
    }

    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        await _online.ExpireAsync(ct);
        var rows = await _online.PendingAsync(ct);
        var term = (q ?? "").Trim();
        if (term.Length > 0)
        {
            var t = term.ToUpperInvariant();
            rows = rows.Where(b => b.Code.Contains(t) || (b.PaymentRef ?? "").Contains(term)
                || b.Phone.Contains(term) || b.PassengerName.Contains(term)).ToList();
        }
        ViewData["Q"] = term;
        ViewData["CanConfirm"] = Permissions.Has(User.ToRole() ?? Role.BookingClerk, Capability.BookTicket);
        ViewData["Trips"] = (await _db.Trips.AsNoTracking().ToListAsync(ct)).ToDictionary(t => t.Id, t => t.LineName);
        ViewData["MaxOnlineId"] = await _online.MaxIdAsync(ct);
        // علامة بداية إشعارات الدفع: لحظة فتح الشاشة (أمر المالك ٣١ ديسمبر).
        ViewData["PaidAfterIso"] = _clock.UtcNow.ToString("o");
        // أمر المالك ١ يناير: رابط الدفع المحفوظ لكل حجز إلكتروني (يُعرض للموظف ليرسله للعميل).
        var payLinks = new Dictionary<string, string>();
        foreach (var row in rows)
        {
            var token = await HttpContext.RequestServices
                .GetRequiredService<CodeBus.Core.Services.SettingsService>()
                .GetAsync($"booking.paylink.{row.Code}", "", ct);
            if (!string.IsNullOrWhiteSpace(token))
                payLinks[row.Code] = $"{Request.Scheme}://{Request.Host}/pl/{token}";
        }
        ViewData["PayLinks"] = payLinks;
        return View(rows);
    }

    /// <summary>
    /// أمر المالك ٣١ ديسمبر: إشعار خفيف بالحجوزات الإلكترونية الجديدة. يُنادى من الشاشة كل ٤٥ ثانية،
    /// ويقرأ فوق علامة مائية (afterId) — عدّاد + آخر ٨ صفوف فقط، بلا تحميل الجدول.
    /// </summary>
    [HttpGet]
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> NewFeed(int afterId, string? afterPaid, CancellationToken ct)
    {
        var (count, items) = await _online.NewSinceAsync(afterId, 8, ct);
        DateTime paidAfter = DateTime.TryParse(afterPaid, null, System.Globalization.DateTimeStyles.RoundtripKind, out var pa)
            ? pa.ToUniversalTime() : _clock.UtcNow;
        var (paidCount, paidItems) = await _online.PaidSinceAsync(paidAfter, 8, ct);
        if (count == 0 && paidCount == 0)
            return Json(new { count = 0, items = Array.Empty<object>(), paidCount = 0, paidItems = Array.Empty<object>() });
        var ids = items.Select(i => i.TripId).Concat(paidItems.Select(i => i.TripId)).Distinct().ToList();
        var trips = await _db.Trips.AsNoTracking().Where(t => ids.Contains(t.Id))
            .Select(t => new { t.Id, t.LineName }).ToDictionaryAsync(t => t.Id, t => t.LineName, ct);
        return Json(new
        {
            count,
            items = items.Select(i => new
            {
                id = i.Id,
                code = i.Code,
                name = i.PassengerName,
                seat = i.SeatNumber,
                trip = trips.TryGetValue(i.TripId, out var line) && !string.IsNullOrWhiteSpace(line) ? line : "رحلة #" + i.TripId,
                at = i.CreatedAtUtc.ToString("o"),
                status = CodeBus.Core.Domain.OnlineBooking.StatusAr(i.Status)
            }),
            paidCount,
            paidItems = paidItems.Select(i => new
            {
                id = i.Id,
                code = i.Code,
                name = i.PassengerName,
                amount = i.Amount,
                paymentRef = i.PaymentRef ?? "",
                last4 = i.PayerLast4 ?? "",
                seat = i.SeatNumber,
                trip = trips.TryGetValue(i.TripId, out var line) && !string.IsNullOrWhiteSpace(line) ? line : "رحلة #" + i.TripId,
                at = i.PaidAtUtc.ToString("o")
            })
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Confirm(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await _online.ConfirmAsync(actor, id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"أُصدرت التذكرة {r.Value!.TicketNumber} باسم {r.Value.PassengerName} على المقعد {r.Value.SeatNumber}."
            : r.Error;
        return r.Succeeded
            ? RedirectToAction("View", "Tickets", new { id = r.Value!.Id })
            : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Reject(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await _online.RejectAsync(actor, id, reason, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? "رُفض الحجز وسُجّل السبب، وعاد المقعد للبيع."
            : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
