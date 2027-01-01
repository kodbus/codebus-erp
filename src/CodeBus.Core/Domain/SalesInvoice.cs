namespace CodeBus.Core.Domain;

/// <summary>
/// فاتورة بيع ضريبية (البند ٣١): مستند مستقل عن التذكرة — التذكرة إثبات سفر وليست فاتورة.
/// تحمل رقمًا متسلسلًا لكل سنة، وبيانات العميل ورقمه الضريبي، وسطورًا بمبالغها ونسبة الضريبة ومجموعها.
/// **بلا ترحيل محاسبي** في هذه المرحلة: حساب ضريبة القيمة المضافة ليس في دليل الحسابات بعد،
/// وقرار الحساب ونسبته للمالك.
/// </summary>
public class SalesInvoice
{
    public int Id { get; set; }
    /// <summary>رقم الفاتورة: INV-yyyy-NNNN متسلسل لكل سنة.</summary>
    public string Number { get; set; } = string.Empty;
    public DateTime IssuedAtUtc { get; set; }
    public int OfficeId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerTaxNumber { get; set; }
    public string? CustomerPhone { get; set; }
    /// <summary>ربط العميل بسجل العملاء (اختياري) — أساس تطبيق قائمة أسعاره.</summary>
    public int? CustomerId { get; set; }
    /// <summary>قائمة الأسعار المطبَّقة على الفاتورة، ونسبتها — تُحفظ للعلم ولا تُخفى.</summary>
    public int? PriceListId { get; set; }
    public decimal PriceListDiscount { get; set; }
    /// <summary>نسبة الضريبة المطبقة على الفاتورة (من الإعدادات وقت الإنشاء).</summary>
    public decimal TaxPercent { get; set; }
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }
    /// <summary>مرجع خارجي (تذكرة/رحلة) — اختياري.</summary>
    public int? TripId { get; set; }
    public int? TicketId { get; set; }
    public string? Note { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public int CreatedByUserId { get; set; }
    public List<SalesInvoiceLine> Lines { get; set; } = new();
}

public class SalesInvoiceLine
{
    public int Id { get; set; }
    public int InvoiceId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal Discount { get; set; }
    /// <summary>قيمة السطر قبل الضريبة = الكمية × السعر − الخصم.</summary>
    public decimal LineTotal { get; set; }
    public decimal TaxAmount { get; set; }
}
