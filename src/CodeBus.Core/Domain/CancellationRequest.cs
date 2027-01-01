namespace CodeBus.Core.Domain;

/// <summary>
/// طلب إلغاء حجز مدفوع (أمر المالك ٢٤ ديسمبر): يمر على موافقة، ويمكن تعديل مسار الصرف قبل الموافقة،
/// ثم خطوة صرف منفصلة (نقدية من الخزينة أو تحويل لموظف). التذكرة تبقى سارية حتى الصرف.
/// </summary>
public class CancellationRequest
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public string TicketNumber { get; set; } = string.Empty;
    public int OfficeId { get; set; }
    public int RequestedOfficeId { get; set; }
    public int RequestedByUserId { get; set; }
    public string RequestedByName { get; set; } = string.Empty;
    public DateTime RequestedAtUtc { get; set; }

    /// <summary>pending_approval / awaiting_payout / paid / rejected / cancelled.</summary>
    public string Status { get; set; } = "pending_approval";

    public decimal Amount { get; set; }

    /// <summary>أرقام وقت الطلب: المدفوع، ونسبة الشريحة، والرسم الباقي، ووقت الحساب — تُحفظ ولا تُعاد حَسبًا في العرض.</summary>
    public decimal PaidAmount { get; set; }
    public int FeePercent { get; set; }
    public decimal FeeAmount { get; set; }
    public DateTime? QuotedAtUtc { get; set; }

    /// <summary>cash = نقدية من الخزينة · transfer = تحويل لموظف.</summary>
    public string PayoutMethod { get; set; } = "cash";
    public int? PayoutToEmployeeId { get; set; }
    public string? Reason { get; set; }
    public string Reference { get; set; } = string.Empty;

    public int? ApproverUserId { get; set; }
    public string? ApproverName { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public string? DecisionNote { get; set; }

    public DateTime? PaidAtUtc { get; set; }
    public int? PaidByUserId { get; set; }
    public int? PayoutTransactionId { get; set; }
}
