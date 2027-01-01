namespace CodeBus.Core.Domain;

/// <summary>سائق مستقل باسمه ورقمه، ويتبع مكتبًا.</summary>
public class Driver
{
    public int Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? LicenseNumber { get; set; }
    public int OfficeId { get; set; }
    /// <summary>البند ٦٨: حساب المستخدم المرتبط بهذا السجل (اختياري) — لتظهر «رحلاتي» في يوميته.</summary>
    public int? UserId { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>انتهاء رخصة السائق (تاريخ فقط).</summary>
    public DateTime? LicenceExpiry { get; set; }

    /// <summary>الرقم القومي (اختياري) — كما في شاشة القديمة.</summary>
    public string? NationalId { get; set; }

    /// <summary>تاريخ التعيين (اختياري).</summary>
    public DateTime? HireDate { get; set; }

    /// <summary>العنوان (اختياري).</summary>
    public string? Address { get; set; }

    /// <summary>الأجر الافتراضي للرحلة — يُقترح عند جدولة رحلة لهذا السائق.</summary>
    public decimal DefaultPay { get; set; }
}
