namespace CodeBus.Core.Domain;

/// <summary>قطعة غيار في المخزن: اسم وكود وكمية وسعر.</summary>
public class Part
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public int Quantity { get; set; }
    public int MinQuantity { get; set; }
    public decimal UnitPrice { get; set; }
    public int? OfficeId { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>طريقة التتبع (البند ٤٥): none · serial (رقم تسلسلي) · expiry (صلاحية) · batch (دفعة).</summary>
    public string TrackingType { get; set; } = "none";
    /// <summary>تاريخ انتهاء الصلاحية yyyy-MM-dd عند التتبع بالصلاحية أو الدفعة.</summary>
    public string? ExpiryDate { get; set; }
    /// <summary>رقم الدفعة عند التتبع بالدفعة.</summary>
    public string? BatchNumber { get; set; }
    /// <summary>باركود الصنف كما يُطبع على العلبة أو يُقرأ من ملصق الميزان (البند ٤٦).</summary>
    public string? Barcode { get; set; }

    /// <summary>وحدة القياس (البند ٤٤) — اختيارية، ولا تُفرض على الأصناف القائمة.</summary>
    public string? Unit { get; set; }
    /// <summary>التصنيف (البند ٤٤) — اختياري.</summary>
    public string? Category { get; set; }
    /// <summary>الماركة (البند ٤٤) — اختيارية.</summary>
    public string? Brand { get; set; }

    /// <summary>مدة ضمان القطعة بالأشهر (أمر المالك ٢٥ ديسمبر). صفر = بلا ضمان.</summary>
    public int WarrantyMonths { get; set; }

    public static string TrackingName(string t) => t switch
    {
        "serial" => "رقم تسلسلي",
        "expiry" => "صلاحية",
        "batch" => "دفعة",
        _ => "بلا تتبع"
    };
}

/// <summary>حركة مخزن: إدخال أو إخراج قطعة، بالكمية والتاريخ ومن نفّذها.</summary>
public class PartMove
{
    public int Id { get; set; }
    public int PartId { get; set; }
    public int Quantity { get; set; }
    public string Type { get; set; } = "in";
    public string? Note { get; set; }
    public DateTime AtUtc { get; set; }
    public int UserId { get; set; }
}
