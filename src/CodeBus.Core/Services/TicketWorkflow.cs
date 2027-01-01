using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// قفل سير العمل (أمر المالك ٢٩ ديسمبر): مسار واحد لحالة التذكرة، لا قفز خطوات ولا رجوع من حالة نهائية.
/// كل انتقال يمرّ من هنا، ويُسجَّل بمن فعله ووقته والسبب. الحالات النهائية لا تخرج منها.
/// </summary>
public static class TicketWorkflow
{
    /// <summary>الانتقالات المسموحة: من → إلى.</summary>
    private static readonly Dictionary<TicketStatus, TicketStatus[]> Allowed = new()
    {
        // تذكرة سارية: تُلغى، أو تصير «لم يستقل» بعد انطلاق الحافلة.
        [TicketStatus.Issued] = new[] { TicketStatus.Cancelled, TicketStatus.NoShow },
        // حجز بانتظار المراجعة (تعارض مقعد): يُعتمد، أو يُلغى — ولا يبقى معلّقًا بلا قرار.
        [TicketStatus.PendingReview] = new[] { TicketStatus.Issued, TicketStatus.Cancelled },
        // نهائيتان: لا خروج منهما. التصحيح يكون بتذكرة جديدة، لا بتغيير الماضي.
        [TicketStatus.Cancelled] = Array.Empty<TicketStatus>(),
        [TicketStatus.NoShow] = Array.Empty<TicketStatus>()
    };

    public static bool IsFinal(TicketStatus s) => s is TicketStatus.Cancelled or TicketStatus.NoShow;

    public static bool CanTransition(TicketStatus from, TicketStatus to)
        => from != to && Allowed.TryGetValue(from, out var list) && list.Contains(to);

    /// <summary>
    /// يطبّق الانتقال إن كان مسموحًا، ويعيد خطأً عربيًا واضحًا إن لم يكن. لا يكتب في القاعدة بنفسه.
    /// </summary>
    public static OperationResult Transition(Ticket ticket, TicketStatus to, Actor actor, DateTime nowUtc, string? reason = null)
    {
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "missing");
        var from = ticket.Status;
        if (from == to) return OperationResult.Fail("التذكرة في هذه الحالة بالفعل.", "same_status");
        if (IsFinal(from))
            return OperationResult.Fail(
                from == TicketStatus.Cancelled
                    ? "التذكرة ملغاة — حالة نهائية لا تُغيَّر. التصحيح بتذكرة جديدة."
                    : "التذكرة مسجّلة «لم يستقل» — حالة نهائية لا تُغيَّر.",
                "final_state");
        if (!CanTransition(from, to))
            return OperationResult.Fail($"انتقال غير مسموح: {from.Ar()} ← {to.Ar()}.", "bad_transition");

        ticket.Status = to;
        if (to == TicketStatus.Cancelled)
        {
            ticket.CancelledAtUtc = nowUtc;
            ticket.CancelledByUserId = actor.UserId;
            ticket.CancelReason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        }
        return OperationResult.Ok();
    }

    /// <summary>سطر التدقيق الموحّد لكل خطوة في مسار التذكرة.</summary>
    public static string AuditLine(Ticket ticket, TicketStatus from, TicketStatus to, Actor actor, DateTime nowUtc, string? reason)
        => $"تذكرة {ticket.TicketNumber}: {from.Ar()} ← {to.Ar()} · المنفّذ {actor.UserName} · {Fmt.DateTime12(nowUtc)}"
           + (string.IsNullOrWhiteSpace(reason) ? "" : $" · السبب: {reason!.Trim()}");
}
