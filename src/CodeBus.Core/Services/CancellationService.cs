using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// إلغاء الحجز المدفوع كطلب موافقة (أمر المالك ٢٤ ديسمبر): يُفعَّل بمفتاح في الإعدادات
/// «الإلغاء المدفوع يحتاج موافقة» (مطفأ افتراضيًا فلا يتغيّر سلوك المكاتب الحيّة).
/// الدورة: طلب ← (تعديل المسار قبل الموافقة) ← موافقة أو رفض ← صرف منفصل (نقدية أو تحويل لموظف).
/// </summary>
public sealed class CancellationService
{
    public const string NeedsApprovalKey = "cancel.paidNeedsApproval";

    private readonly CodeBusDbContext _db;
    private readonly BookingService _booking;
    private readonly SettingsService _settings;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public CancellationService(CodeBusDbContext db, BookingService booking, SettingsService settings,
        AuditService audit, IAppClock clock)
    {
        _db = db; _booking = booking; _settings = settings; _audit = audit; _clock = clock;
    }

    public async Task<bool> NeedsApprovalAsync(CancellationToken ct = default)
        => (await _settings.GetAsync(NeedsApprovalKey, "0", ct)) == "1";

    public static string StatusName(string status) => status switch
    {
        "pending_approval" => "بانتظار الموافقة",
        "awaiting_payout" => "بانتظار الصرف",
        "paid" => "مصروف",
        "rejected" => "مرفوض",
        "cancelled" => "ملغى",
        _ => status
    };

    public static string PayoutName(string method) => method switch
    {
        "transfer" => "تحويل لموظف",
        _ => "نقدية من الخزينة"
    };

    /// <summary>
    /// حساب المرتجع والرسم قبل الإلغاء: الشرائح تُقاس بالساعات من وقت تحرك الرحلة لا من وقت الحجز.
    /// بلا شرائح محفوظة = لا رسم، فيُرد كامل المدفوع.
    /// </summary>
    public sealed record Quote(decimal Paid, int FeePercent, decimal Fee, decimal Refund, double HoursBefore,
        DateTime? DepartureAtUtc, IReadOnlyList<RefundPolicyService.Tier> Tiers);

    public async Task<OperationResult<Quote>> QuoteAsync(Actor actor, int ticketId, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<Quote>.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(ticket.OfficeId))
            return OperationResult<Quote>.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden");
        var departure = await _db.Trips.AsNoTracking().Where(t => t.Id == ticket.TripId)
            .Select(t => (DateTime?)t.DepartureAtUtc).FirstOrDefaultAsync(ct);
        var policy = await new RefundPolicyService(_settings, _db).LoadAsync(ct);
        var hours = departure is DateTime d ? (d - _clock.UtcNow).TotalHours : 0d;
        // المفتاح مطفأ افتراضيًا: بلا تفعيل يُرد كامل المدفوع ولو كانت الشرائح محفوظة (أمر المالك ٣٠ ديسمبر).
        var activeTiers = policy.ActiveTiers;
        var percent = activeTiers.Count == 0 ? 0 : RefundPolicyService.FeePercentFor(activeTiers, TimeSpan.FromHours(hours));
        var paid = decimal.Round(ticket.PaidAmount, 2);
        var fee = decimal.Round(paid * percent / 100m, 2);
        var refund = paid - fee;
        if (refund < 0m) refund = 0m;
        return OperationResult<Quote>.Ok(new Quote(paid, percent, fee, refund, hours, departure, activeTiers));
    }

    /// <summary>إنشاء طلب إلغاء. لا يمسّ التذكرة ولا الخزينة؛ التذكرة تبقى سارية حتى الصرف.</summary>
    public async Task<OperationResult<CancellationRequest>> RequestAsync(Actor actor, int ticketId, string? reason,
        decimal? refundAmount, string? payoutMethod, int? payoutToEmployeeId, CancellationToken ct = default)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<CancellationRequest>.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(ticket.OfficeId))
            return OperationResult<CancellationRequest>.Fail("هذه التذكرة تخص مكتبًا آخر.", "forbidden");
        if (ticket.Status == TicketStatus.Cancelled)
            return OperationResult<CancellationRequest>.Fail("التذكرة ملغاة بالفعل.", "already_cancelled");
        var open = await _db.CancellationRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.TicketId == ticketId && (r.Status == "pending_approval" || r.Status == "awaiting_payout"), ct);
        if (open is not null)
            return OperationResult<CancellationRequest>.Fail("لهذه التذكرة طلب إلغاء قائم بالفعل.", "already_requested");

        var now = _clock.UtcNow;
        var quoteResult = await QuoteAsync(actor, ticketId, ct);
        if (!quoteResult.Succeeded || quoteResult.Value is null)
            return OperationResult<CancellationRequest>.Fail(quoteResult.Error ?? "تعذّر حساب المرتجع.", quoteResult.Code);
        var quote = quoteResult.Value;
        var request = new CancellationRequest
        {
            TicketId = ticketId,
            TicketNumber = ticket.TicketNumber,
            OfficeId = ticket.OfficeId,
            RequestedByUserId = actor.UserId,
            RequestedByName = actor.UserName,
            RequestedOfficeId = actor.OfficeId ?? ticket.OfficeId,
            RequestedAtUtc = now,
            Amount = decimal.Round(refundAmount ?? quote.Refund, 2),
            PaidAmount = quote.Paid,
            FeePercent = quote.FeePercent,
            FeeAmount = quote.Fee,
            QuotedAtUtc = now,
            PayoutMethod = string.IsNullOrWhiteSpace(payoutMethod) ? "cash" : payoutMethod!,
            PayoutToEmployeeId = payoutToEmployeeId,
            Status = "pending_approval",
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim(),
            Reference = $"CX-{now:yyyyMMddHHmmss}-{ticketId}"
        };
        _db.CancellationRequests.Add(request);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب إلغاء حجز مدفوع", "CancellationRequest", request.Id.ToString(),
            $"تذكرة {ticket.TicketNumber} — المدفوع {Fmt.Money(request.PaidAmount)} — رسم {request.FeePercent}% = {Fmt.Money(request.FeeAmount)} — المرتجع {Fmt.Money(request.Amount)} — {PayoutName(request.PayoutMethod)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CancellationRequest>.Ok(request);
    }

    /// <summary>تعديل مسار الصرف قبل الموافقة فقط (المبلغ/الطريقة/الموظف).</summary>
    public async Task<OperationResult<CancellationRequest>> UpdateRouteAsync(Actor actor, int requestId,
        decimal? refundAmount, string? payoutMethod, int? payoutToEmployeeId, string? reason, CancellationToken ct = default)
    {
        var request = await _db.CancellationRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null) return OperationResult<CancellationRequest>.Fail("الطلب غير موجود.", "not_found");
        if (request.Status != "pending_approval")
            return OperationResult<CancellationRequest>.Fail("لا يمكن تعديل المسار بعد الموافقة.", "not_pending");
        if (request.RequestedByUserId != actor.UserId && !actor.SeesAllOffices)
            return OperationResult<CancellationRequest>.Fail("تعديل المسار لصاحب الطلب أو الإدارة.", "forbidden");
        if (refundAmount is decimal amount && amount >= 0m)
        {
            // المبلغ لا يُكتب يدويًا: يُحسب من شرائح السياسة بالساعات. أي رقم مخالف يُرفض ويُعرض الصحيح.
            var quoteResult = await QuoteAsync(actor, request.TicketId, ct);
            if (quoteResult.Succeeded && quoteResult.Value is not null
                && decimal.Abs(decimal.Round(amount, 2) - quoteResult.Value.Refund) > 0.004m)
                return OperationResult<CancellationRequest>.Fail(
                    $"المرتجع يُحسب من الشرائح: {Fmt.Money(quoteResult.Value.Refund)} (رسم {quoteResult.Value.FeePercent}%). لا يُكتب يدويًا.", "amount_from_policy");
            request.Amount = decimal.Round(amount, 2);
        }
        if (!string.IsNullOrWhiteSpace(payoutMethod)) request.PayoutMethod = payoutMethod!;
        request.PayoutToEmployeeId = payoutToEmployeeId ?? request.PayoutToEmployeeId;
        if (reason is not null) request.Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        _audit.Log(actor, "تعديل مسار إلغاء", "CancellationRequest", request.Id.ToString(),
            $"{request.TicketNumber} — {Fmt.Money(request.Amount)} — {PayoutName(request.PayoutMethod)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CancellationRequest>.Ok(request);
    }

    /// <summary>موافقة أو رفض. الموافقة تنقل الطلب إلى «بانتظار الصرف» ولا تصرف شيئًا.</summary>
    public async Task<OperationResult<CancellationRequest>> DecideAsync(Actor actor, int requestId, bool approve,
        string? note, CancellationToken ct = default)
    {
        if (!ApprovalService.CanApprove(actor.Role))
            return OperationResult<CancellationRequest>.Fail("الموافقة من صلاحية المالك أو المدير أو المحاسب.", "forbidden");
        var request = await _db.CancellationRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null) return OperationResult<CancellationRequest>.Fail("الطلب غير موجود.", "not_found");
        if (request.Status != "pending_approval")
            return OperationResult<CancellationRequest>.Fail($"الطلب {StatusName(request.Status)}.", "not_pending");
        if (request.RequestedByUserId == actor.UserId)
            return OperationResult<CancellationRequest>.Fail("لا يعتمد الموظف طلبه بنفسه.", "self_approval");

        request.Status = approve ? "awaiting_payout" : "rejected";
        request.ApproverUserId = actor.UserId;
        request.ApproverName = actor.UserName;
        request.ApprovedAtUtc = _clock.UtcNow;
        request.DecisionNote = string.IsNullOrWhiteSpace(note) ? (approve ? "اعتُمد" : "مرفوض") : note!.Trim();
        _audit.Log(actor, approve ? "اعتماد إلغاء" : "رفض إلغاء", "CancellationRequest", request.Id.ToString(),
            $"{request.TicketNumber} — {Fmt.Money(request.Amount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CancellationRequest>.Ok(request);
    }

    /// <summary>خطوة الصرف المنفصلة: تُلغي التذكرة وتصرف المرتجع (نقدية من الخزينة أو تحويل لموظف).</summary>
    public async Task<OperationResult<CancellationRequest>> PayAsync(Actor actor, int requestId, CancellationToken ct = default)
    {
        var request = await _db.CancellationRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null) return OperationResult<CancellationRequest>.Fail("الطلب غير موجود.", "not_found");
        if (request.Status != "awaiting_payout")
            return OperationResult<CancellationRequest>.Fail($"الطلب {StatusName(request.Status)} ولا يُصرف الآن.", "not_awaiting_payout");
        if (!ApprovalService.CanApprove(actor.Role))
            return OperationResult<CancellationRequest>.Fail("الصرف من صلاحية المالك أو المدير أو المحاسب.", "forbidden");

        // الرقم المعتمد هو الرقم الذي يخرج. إن تغيّر الرسم باقتراب التحرك فلا يخرج مبلغ مخالف للمعتمد:
        // يُحدَّث الطلب بالرقم الجديد ويُعاد للموافقة، ويُسجّل الفرق في سجل التدقيق.
        var quoteResult = await QuoteAsync(actor, request.TicketId, ct);
        if (!quoteResult.Succeeded || quoteResult.Value is null)
            return OperationResult<CancellationRequest>.Fail(quoteResult.Error ?? "تعذّر حساب المرتجع.", quoteResult.Code);
        var quote = quoteResult.Value;
        if (decimal.Abs(quote.Refund - request.Amount) > 0.004m)
        {
            var previous = request.Amount;
            request.Amount = quote.Refund;
            request.PaidAmount = quote.Paid;
            request.FeePercent = quote.FeePercent;
            request.FeeAmount = quote.Fee;
            request.QuotedAtUtc = _clock.UtcNow;
            request.Status = "pending_approval";
            request.DecisionNote = $"تغيّر رسم الإلغاء بعد الموافقة: المرتجع {Fmt.Money(quote.Refund)} بدل {Fmt.Money(previous)} — أُعيد الطلب للموافقة.";
            _audit.Log(actor, "تغيّر رسم الإلغاء", "CancellationRequest", request.Id.ToString(),
                $"{request.TicketNumber} — {Fmt.Money(previous)} ← {Fmt.Money(quote.Refund)} (رسم {quote.FeePercent}%)");
            await _db.SaveChangesAsync(ct);
            return OperationResult<CancellationRequest>.Fail(
                $"تغيّر رسم الإلغاء مع اقتراب التحرك: المرتجع الآن {Fmt.Money(quote.Refund)} بدل {Fmt.Money(previous)} المعتمد — أُعيد الطلب للموافقة.", "quote_changed");
        }

        var cancel = await _booking.CancelTicketAsync(request.TicketId,
            $"إلغاء معتمد {request.Reference}" + (string.IsNullOrWhiteSpace(request.Reason) ? "" : " — " + request.Reason), actor, ct);
        if (!cancel.Succeeded)
            return OperationResult<CancellationRequest>.Fail(cancel.Error ?? "تعذّر إلغاء التذكرة.", cancel.Code);

        var now = _clock.UtcNow;
        request.Status = "paid";
        request.PaidAtUtc = now;
        request.PaidByUserId = actor.UserId;
        var lastMovement = await _db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == request.TicketId && m.Direction == LedgerDirection.Out)
            .OrderByDescending(m => m.Id).Select(m => (int?)m.Id).FirstOrDefaultAsync(ct);
        request.PayoutTransactionId = lastMovement;
        _audit.Log(actor, "صرف مرتجع إلغاء", "CancellationRequest", request.Id.ToString(),
            $"{request.TicketNumber} — {Fmt.Money(request.Amount)} — {PayoutName(request.PayoutMethod)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<CancellationRequest>.Ok(request);
    }

    public sealed record Counters(int AwaitingApproval, int AwaitingPayout, int OtherOffices, int Mine, int Finished);

    public async Task<(Counters Counters, IReadOnlyList<CancellationRequest> Rows)> ListAsync(Actor actor, string tab,
        CancellationToken ct = default)
    {
        var all = await _db.CancellationRequests.AsNoTracking().OrderByDescending(r => r.Id).ToListAsync(ct);
        var visible = actor.SeesAllOffices
            ? all
            : all.Where(r => r.OfficeId == (actor.OfficeId ?? 0) || r.RequestedByUserId == actor.UserId).ToList();

        var awaitingApproval = visible.Where(r => r.Status == "pending_approval").ToList();
        var awaitingPayout = visible.Where(r => r.Status == "awaiting_payout").ToList();
        var otherOffices = visible.Where(r => actor.OfficeId is int mineOffice
            && r.OfficeId == mineOffice && r.RequestedOfficeId != mineOffice).ToList();
        var mine = visible.Where(r => r.RequestedByUserId == actor.UserId).ToList();
        var finished = visible.Where(r => r.Status is "paid" or "rejected" or "cancelled").ToList();

        var rows = tab switch
        {
            "approval" => awaitingApproval,
            "payout" => awaitingPayout,
            "other" => otherOffices,
            "mine" => mine,
            "finished" => finished,
            _ => visible
        };
        return (new Counters(awaitingApproval.Count, awaitingPayout.Count, otherOffices.Count, mine.Count, finished.Count), rows);
    }
}
