namespace CodeBus.Core.Domain;

/// <summary>
/// جدول الصيانة الوقائية (بند المالك ٢٨ ديسمبر، البند ١): لكل حافلة ولكل صنف (زيت، فلتر زيت،
/// فلتر هواء، فلتر سولار، فرامل، إطارات، بطارية، تكييف، سيور) موعد بالكيلومتر وبالزمن معًا،
/// وآخر تنفيذ. التنبيه يسبق الموعد (٥٠٠ كم أو ٧ أيام) لا يلحقه.
/// </summary>
public class PreventivePlan
{
    public int Id { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    /// <summary>صنف الصيانة من PreventiveItems.All.</summary>
    public string ItemType { get; set; } = string.Empty;
    /// <summary>الدورة بالكيلومتر (٠ = بلا حد كيلومتر).</summary>
    public int KmInterval { get; set; }
    /// <summary>الدورة بالزمن بالأيام (٠ = بلا حد زمني).</summary>
    public int DaysInterval { get; set; }
    public DateTime? LastDoneAtUtc { get; set; }
    public int? LastDoneKm { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
}

/// <summary>أصناف الصيانة الوقائية الثابتة — تُعرض في الشاشة بهذا الترتيب.</summary>
public static class PreventiveItems
{
    public static readonly string[] All =
    {
        "زيت المحرك", "فلتر زيت", "فلتر هواء", "فلتر سولار", "فرامل", "إطارات", "بطارية", "تكييف", "سيور"
    };

    public static bool IsKnown(string? item) => item is not null && All.Contains(item);
}
