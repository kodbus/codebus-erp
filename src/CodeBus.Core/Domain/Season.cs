namespace CodeBus.Core.Domain;

/// <summary>
/// البند ٦٦: موسم — فترة أسعار (زيادة أو خصم بنسبة) تُطبَّق على الرحلات الواقعة داخلها.
/// معطّل افتراضيًا: بلا مواسم = كل الأسعار كما هي.
/// </summary>
public class Season
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    /// <summary>increase = زيادة · discount = خصم.</summary>
    public string Kind { get; set; } = "increase";
    public decimal Percent { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static string KindName(string k) => k == "discount" ? "خصم" : "زيادة";
}
