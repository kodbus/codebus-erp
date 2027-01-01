namespace CodeBus.Core.Domain;

/// <summary>
/// قفل يوم بعد التقفيل (الفكرة ٤، أمر المالك ٢٧ ديسمبر): لا تعديل على مستندات يوم مقفول
/// إلا بموافقة مسجّلة باسم المالك — بمن ومتى ولماذا.
/// </summary>
public class DayLock
{
    public int Id { get; set; }
    /// <summary>اليوم بصيغة yyyy-MM-dd (توقيت القاهرة).</summary>
    public string Day { get; set; } = string.Empty;
    public DateTime LockedAtUtc { get; set; }
    public int LockedByUserId { get; set; }
    public string LockedByName { get; set; } = string.Empty;
    public DateTime? UnlockedAtUtc { get; set; }
    public int? UnlockedByUserId { get; set; }
    public string? UnlockedByName { get; set; }
    /// <summary>لماذا فُتح اليوم المقفول — مكتوب إلزامًا.</summary>
    public string? UnlockReason { get; set; }
}
