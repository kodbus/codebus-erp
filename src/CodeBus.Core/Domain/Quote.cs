namespace CodeBus.Core.Domain;

/// <summary>
/// عرض سعر (البند ٣٧): مستند للعميل بأسعار مقترحة وصلاحية، ولا يُحرّك مالًا ولا يُرحّل قيدًا.
/// عند قبوله يُحوَّل إلى فاتورة ضريبية بضغطة واحدة، فيبقى الأصل (العرض) والنتيجة (الفاتورة) موثّقين.
/// </summary>
public class Quote
{
    public int Id { get; set; }
    /// <summary>رقم العرض: QT-yyyy-NNNN متسلسل لكل سنة.</summary>
    public string Number { get; set; } = string.Empty;
    public DateTime IssuedAtUtc { get; set; }
    public DateTime ValidUntil { get; set; }
    public int OfficeId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public decimal TaxPercent { get; set; }
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }
    /// <summary>open / converted / cancelled.</summary>
    public string Status { get; set; } = "open";
    /// <summary>الفاتورة الناتجة عند التحويل.</summary>
    public int? InvoiceId { get; set; }
    public string? Note { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public int CreatedByUserId { get; set; }
    public List<QuoteLine> Lines { get; set; } = new();

    public static string StatusName(string s) => s switch
    {
        "converted" => "محوَّل إلى فاتورة",
        "cancelled" => "ملغى",
        _ => "مفتوح"
    };
}

public class QuoteLine
{
    public int Id { get; set; }
    public int QuoteId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal Discount { get; set; }
    public decimal LineTotal { get; set; }
}
