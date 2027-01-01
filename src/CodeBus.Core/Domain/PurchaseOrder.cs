namespace CodeBus.Core.Domain;

/// <summary>
/// أمر شراء لمورد (البند ٤٠): مستند يسبق الفاتورة، بحالة مفتوح ← مُستلَم، أو ملغى بقيد عكسي لا بالحذف.
/// لا يُحرّك مالًا ولا يُرحّل قيدًا: التكلفة تُثبت عند وصول فاتورة الشراء.
/// </summary>
public class PurchaseOrder
{
    public int Id { get; set; }
    /// <summary>رقم الأمر: PO-yyyy-NNNN متسلسل لكل سنة.</summary>
    public string Number { get; set; } = string.Empty;
    public int SupplierId { get; set; }
    public string Date { get; set; } = string.Empty;
    /// <summary>تاريخ الوصول المتوقع (اختياري).</summary>
    public string? ExpectedDate { get; set; }
    public decimal Total { get; set; }
    /// <summary>open · received · cancelled</summary>
    public string Status { get; set; } = "open";
    public string? Note { get; set; }
    public DateTime? ReceivedAtUtc { get; set; }
    public int? ReceivedByUserId { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public int? CancelledByUserId { get; set; }
    public int OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static string StatusName(string s) => s switch
    {
        "received" => "مُستلَم",
        "cancelled" => "ملغى",
        _ => "مفتوح"
    };
}
