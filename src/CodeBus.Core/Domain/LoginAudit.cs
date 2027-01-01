namespace CodeBus.Core.Domain;

/// <summary>
/// سجل دخول مستقل (بند الحماية ٤ في ورقة المالك): كل محاولة دخول، ناجحة أو فاشلة، بوقتها وجهازها.
/// ملحق فقط: لا يُعدَّل ولا يُحذف منه سطر. لا يُكتب فيه أي جزء من كلمة المرور.
/// </summary>
public class LoginAudit
{
    public int Id { get; set; }
    public int? UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; }
    public string? Ip { get; set; }
    public string? Device { get; set; }
    public bool Success { get; set; }
    /// <summary>نجاح · كلمة خاطئة · حساب مقفل · حساب معطّل · اسم غير موجود</summary>
    public string Outcome { get; set; } = string.Empty;
}
