namespace CodeBus.Core.Domain;

/// <summary>
/// إشعار مورد (البند ٤١): مستند يعدّل رصيد المورد بلا خزينة وبلا قيد محاسبي.
/// دائن (مرتجع/خصم من المورد) يُنقص المستحق، ومدين (زيادة على الفاتورة) يزيده. الإلغاء بقيد عكسي لا بالحذف.
/// </summary>
public class SupplierNote
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    /// <summary>credit = دائن (يُنقص المستحق) · debit = مدين (يزيده)</summary>
    public string Kind { get; set; } = "credit";
    public decimal Amount { get; set; }
    public string Date { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    /// <summary>فاتورة الشراء المرتبطة (اختياري).</summary>
    public int? PurchaseInvoiceId { get; set; }
    public bool Cancelled { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public int? CancelledByUserId { get; set; }
    public int OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static string KindName(string k) => k == "debit" ? "مدين (زيادة)" : "دائن (مرتجع/خصم)";
}
