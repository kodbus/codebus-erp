namespace CodeBus.Core.Domain;

/// <summary>
/// البند ٧٩ — نقطة استلام وتسليم شحن في مدينة، غير المكتب.
/// العميل يسلّم الطرد أو يستلمه من نقطة (كشك/محل) لها عنوان وتليفون ومواعيد عمل،
/// وكل نقطة تتبع مكتبًا ومحطة (مدينة) لتظهر في الشحنة والتتبع.
/// </summary>
public class ShippingPoint
{
    public int Id { get; set; }
    /// <summary>اسم النقطة كما يُقال في التليفون — مثال: «نقطة طهطا — كشك عم صابر».</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>المحطة/المدينة التي تخدمها النقطة.</summary>
    public int? StationId { get; set; }
    /// <summary>العنوان التفصيلي.</summary>
    public string? Address { get; set; }
    /// <summary>تليفون النقطة (يظهر للعميل في التتبع).</summary>
    public string? Phone { get; set; }
    /// <summary>مواعيد العمل — مثال: «٩ ص إلى ٩ م، الجمعة مغلق».</summary>
    public string? Hours { get; set; }
    /// <summary>اسم المسؤول عن النقطة.</summary>
    public string? ContactName { get; set; }
    public int? OfficeId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
