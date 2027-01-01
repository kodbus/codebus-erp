namespace CodeBus.Core.Domain;

/// <summary>موقف أو محطة على خط سير: الاسم والمحافظة والترتيب.</summary>
public class Station
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Governorate { get; set; }
    public int Order { get; set; }
    public int? OfficeId { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>موعد المحطة (اختياري) بصيغة HH:mm — يظهر بجوار محطة الصعود في نموذج البيع.</summary>
    public string? Time { get; set; }

    // طلب المالك ٢٦ ديسمبر: أكثر من قيامة في اليوم — لكل محطة موعد مستقل لكل قيامة.
    public string? Time2 { get; set; }
    public string? Time3 { get; set; }
    public string? Time4 { get; set; }
    public string? Time5 { get; set; }

    /// <summary>رابط خرائط موقع المحطة (يلصقه المالك أو المدير) — يظهر في التذكرة مع QR.</summary>
    public string? MapUrl { get; set; }
}

/// <summary>عميل دائم: اسم وهاتف وموقف ومكتب وملاحظة.</summary>
public class Customer
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public int? StationId { get; set; }
    public string? StationName { get; set; }
    public int? OfficeId { get; set; }

    /// <summary>فئة العميل (جملة/تجزئة…) — طلب المالك ٢٤ ديسمبر.</summary>
    public int? CategoryId { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
