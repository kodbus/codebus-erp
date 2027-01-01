namespace CodeBus.Core.Domain;

/// <summary>البند ٥٦: جهاز بصمة مسجَّل في الشركة — يُسجَّل ليُنسَب استيراد البصمات إليه.</summary>
public class FingerprintDevice
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public string? IpAddress { get; set; }
    public int? Port { get; set; }
    public int? OfficeId { get; set; }
    public Office? Office { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>آخر استيراد بصمات منسوب لهذا الجهاز.</summary>
    public DateTime? LastImportUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}
