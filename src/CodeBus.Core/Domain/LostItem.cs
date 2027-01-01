namespace CodeBus.Core.Domain;

/// <summary>حالة المفقود: مسجَّل · تم التسليم · مُعدم (لا حذف — تغيير حالة فقط).</summary>
public enum LostItemStatus { Registered = 1, Delivered = 2, Disposed = 3 }

public static class LostItemStatusNames
{
    public static string Of(LostItemStatus s) => s switch
    {
        LostItemStatus.Delivered => "تم التسليم",
        LostItemStatus.Disposed => "مُعدم",
        _ => "مسجَّل"
    };
}

/// <summary>
/// سجل المفقودات (أمر المالك ٢٥ ديسمبر): كل غرض يُعثر عليه في حافلة يُسجَّل بمستند،
/// ويُربط بالرحلة والحافلة إن عُرفا، ويُتابع حتى التسليم لصاحبه أو الإعدام. لا حذف — حالة وتدقيق.
/// </summary>
public class LostItem
{
    public int Id { get; set; }
    /// <summary>رقم المستند: LI-yyyyMMdd-XXXX.</summary>
    public string Number { get; set; } = string.Empty;
    /// <summary>تاريخ ووقت العثور.</summary>
    public DateTime FoundAtUtc { get; set; }
    /// <summary>الحافلة التي وُجد فيها (اختياري — قد يُعرف رقمها فقط).</summary>
    public int? BusId { get; set; }
    public string? BusNumber { get; set; }
    /// <summary>الرحلة التي وُجد فيها الغرض (اختياري).</summary>
    public int? TripId { get; set; }
    public string? LineName { get; set; }
    /// <summary>وصف الغرض.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>مكان الحفظ: المكتب أو الخزنة التي حُفظ فيها الغرض.</summary>
    public string? StoragePlace { get; set; }
    /// <summary>من وجده (موظف أو سائق).</summary>
    public string? FoundByName { get; set; }
    public LostItemStatus Status { get; set; } = LostItemStatus.Registered;
    /// <summary>اسم من استلم الغرض ورقم هاتفه — يُكتب عند التسليم فقط.</summary>
    public string? ReceiverName { get; set; }
    public string? ReceiverPhone { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }
    public int? DeliveredByUserId { get; set; }
    public string? Note { get; set; }
    public int OfficeId { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
