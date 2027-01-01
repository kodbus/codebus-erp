namespace CodeBus.Core.Domain;

/// <summary>
/// تحصيل من موظف: مبلغ نقدي سلّمه الموظف لمكتبه، مسجَّل بحركة خزينة داخل بمبلغه نفسه.
/// لا يُسجَّل تحصيل بلا موظف، ولا بمبلغ صفر أو سالب.
/// </summary>
public class EmployeeCollection
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int OfficeId { get; set; }
    public decimal Amount { get; set; }

    /// <summary>طريقة التحصيل: نقدي / فودافون كاش / انستاباي / تحويل بنكي.</summary>
    public string Method { get; set; } = "نقدي";

    public string? Note { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public int UserId { get; set; }
    public string ReferenceNumber { get; set; } = string.Empty;

    /// <summary>حركة الخزينة التي نتجت عن هذا التحصيل — هي مصدر الرصيد، لا يوجد رصيد مزدوج.</summary>
    public int TreasuryTransactionId { get; set; }
}
