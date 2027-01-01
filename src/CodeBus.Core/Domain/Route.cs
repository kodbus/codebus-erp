namespace CodeBus.Core.Domain;

/// <summary>خط سير بين موقفين: الأجرة والمسافة ومدة الرحلة.</summary>
public class Route
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public int FromStationId { get; set; }
    public int ToStationId { get; set; }
    public decimal Fare { get; set; }
    public int Km { get; set; }
    public decimal Hours { get; set; }
    public int? OfficeId { get; set; }

    /// <summary>مجموعة الخط (said/cairo) — تُشتق من مدينة الانطلاق وتُعدَّل يدويًا (أمر المالك ٢:١٨ ص).</summary>
    public string? Group { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>محطات الخط بالترتيب "id,id,..." — تُستخدم في أسعار المحطات. فارغ = من/إلى فقط.</summary>
    public string? StopsJson { get; set; }
    /// <summary>سعر التذكرة من كل محطة على الخط: {"stationId":price}.</summary>
    public string? FaresJson { get; set; }
}
