using System.ComponentModel.DataAnnotations;

namespace CodeBus.Core.Domain;

/// <summary>
/// «المتصلون الآن»: آخر ظهور حقيقي لكل مستخدم داخل البرنامج، مسجَّل من الطلبات نفسها.
/// صف واحد لكل مستخدم (يُحدَّث)، ولا يُخزَّن فيه أي سر.
/// </summary>
public class UserPresence
{
    [Key]
    public int UserId { get; set; }
    /// <summary>بداية الجلسة الحالية (أول ظهور بعد انقطاع).</summary>
    public DateTime LoginAtUtc { get; set; }
    /// <summary>آخر طلب وصل من هذا المستخدم.</summary>
    public DateTime LastSeenUtc { get; set; }
    public string? Device { get; set; }
    public string? Ip { get; set; }
}
