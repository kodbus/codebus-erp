namespace CodeBus.Core.Domain;

/// <summary>
/// إشعار دائن أو مدين (البند ٣٢): مستند تسوية على فاتورة (أو مستقل) — الدائن يُخفّض المستحق،
/// والمدين يزيده. لا يمسّ الخزينة ولا يُرحّل قيدًا، ويُلغى بقيد عكسي (حالة ملغى) لا بحذف.
/// </summary>
public class CreditNote
{
    public int Id { get; set; }
    /// <summary>CN-yyyy-NNNN للدائن و DN-yyyy-NNNN للمدين.</summary>
    public string Number { get; set; } = string.Empty;
    /// <summary>credit = إشعار دائن · debit = إشعار مدين.</summary>
    public string Kind { get; set; } = "credit";
    public int? InvoiceId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTime IssuedAtUtc { get; set; }
    /// <summary>issued / cancelled.</summary>
    public string Status { get; set; } = "issued";
    public DateTime? CancelledAtUtc { get; set; }
    public string? CancelReason { get; set; }
    public int OfficeId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public int CreatedByUserId { get; set; }

    public static string KindName(string kind) => kind == "debit" ? "إشعار مدين" : "إشعار دائن";
    public static string StatusName(string status) => status == "cancelled" ? "ملغى" : "صادر";
}
