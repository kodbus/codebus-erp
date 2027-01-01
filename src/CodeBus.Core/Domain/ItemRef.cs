namespace CodeBus.Core.Domain;

/// <summary>
/// قائمة مرجعية للأصناف (البند ٤٤): تصنيف · ماركة · وحدة قياس · نوع مخزن.
/// تُستخدم لاحقًا في شاشة الأصناف والجرد، ولا تحمل مالًا ولا كميات.
/// </summary>
public class ItemRef
{
    public int Id { get; set; }
    /// <summary>category · brand · unit · warehouse</summary>
    public string Kind { get; set; } = "category";
    public string Name { get; set; } = string.Empty;
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static readonly string[] Kinds = { "category", "brand", "unit", "warehouse" };

    public static string KindName(string k) => k switch
    {
        "brand" => "ماركة",
        "unit" => "وحدة قياس",
        "warehouse" => "نوع مخزن",
        _ => "تصنيف"
    };
}
