namespace CodeBus.Core.Domain;

/// <summary>مشرف على الرحلات والمكاتب: اسم وهاتف ومكتب وبدل شهري.</summary>
public class Supervisor
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public int? OfficeId { get; set; }
    public decimal Pay { get; set; }
    /// <summary>البند ٦٨: حساب المستخدم المرتبط بهذا السجل (اختياري) — لتظهر «رحلاتي» في يوميته.</summary>
    public int? UserId { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
