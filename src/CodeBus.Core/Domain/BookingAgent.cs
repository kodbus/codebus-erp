namespace CodeBus.Core.Domain;

/// <summary>
/// وكيل حجز بالعمولة (قرار المالك في وصف العمل: عمولة مبلغ ثابت لكل تذكرة، لا نسبة).
/// الوكيل يُسجَّل باسمه وهاتفه وعمولته الثابتة، وتُنسب إليه التذاكر، ثم تُسوّى عمولته عن مدة وتُصرف.
/// </summary>
public class BookingAgent
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public int? OfficeId { get; set; }
    public Office? Office { get; set; }
    /// <summary>عمولة ثابتة لكل تذكرة (بالجنيه).</summary>
    public decimal CommissionPerTicket { get; set; }

    /// <summary>
    /// البند ٦١: سقف مستحقات العمولة غير المسوّاة. **اختياري**: فارغه = بلا حد.
    /// تجاوزه تنبيه فقط، ولا يمنع إصدار تذكرة.
    /// </summary>
    public decimal? CreditLimit { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}

/// <summary>تسوية عمولة وكيل عن مدة: عدد التذاكر × العمولة الثابتة، تُعتمد فتُصرف من الخزينة.</summary>
public class AgentSettlement
{
    public int Id { get; set; }
    public int AgentId { get; set; }
    public string AgentName { get; set; } = string.Empty;
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    public int TicketsCount { get; set; }
    public decimal CommissionPerTicket { get; set; }
    public decimal TotalCommission { get; set; }
    public string? Note { get; set; }
    /// <summary>مسودة · معتمد.</summary>
    public string Status { get; set; } = "مسودة";
    public int? TreasuryTransactionId { get; set; }
    public int? JournalEntryId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public int? ApprovedByUserId { get; set; }
}
