namespace CodeBus.Core.Domain;

/// <summary>
/// الدفعة هـ: سعر القطعة عند أكثر من مورد — سطر لكل (قطعة، مورد) بآخر سعر معروف.
/// لا يُحذف سطر قديم: يُحدَّث سعره ويُسجَّل مَن ووقت التحديث.
/// </summary>
public class PartSupplierPrice
{
    public int Id { get; set; }
    public int PartId { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
    public string? Note { get; set; }
}
