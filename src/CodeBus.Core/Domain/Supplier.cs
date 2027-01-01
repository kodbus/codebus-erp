namespace CodeBus.Core.Domain;

/// <summary>مورد: اسم ونوع وهاتف، ورصيده = مجموع فواتيره − مجموع دفعاته.</summary>
public class Supplier
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Kind { get; set; }
    public string? Phone { get; set; }
    public string? Note { get; set; }
    public int? OfficeId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>دفعة لمورد: تُسجَّل حركة خزينة «خارج» بنفس المبلغ.</summary>
public class SupplierPayment
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public decimal Amount { get; set; }
    public string Date { get; set; } = string.Empty;
    public string Method { get; set; } = "نقدي";
    public string? Note { get; set; }
    public int OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public int? TreasuryTransactionId { get; set; }
}
