namespace CodeBus.Core.Domain;

/// <summary>فاتورة شراء من مورد: تُثبَّت على المورد، وتُلغى بقيد عكسي لا بالحذف.</summary>
public class PurchaseInvoice
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public string Number { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string? Kind { get; set; }
    /// <summary>الحساب الذي يُقيَّد عليه: مخزون أو مصروف.</summary>
    public string AccountCode { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public string? Note { get; set; }
    public bool Posted { get; set; }
    public bool Cancelled { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public int? CancelledByUserId { get; set; }
    public int OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}
