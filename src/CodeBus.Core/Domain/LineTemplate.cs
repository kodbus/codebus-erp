namespace CodeBus.Core.Domain;

/// <summary>
/// قالب خط (طلب main ٢٧ ديسمبر): اسم الخط والمدينتان ووقت الانطلاق وسعر مقترح،
/// يُختار في شاشة إنشاء الرحلة فيملأ الحقول بضغطة واحدة فلا يُكتب كل رحلة يدويًا.
/// القالب لا يُحذف: يُوقف ويُرجَع، والسجل يبقى (قاعدة المالك: الإبطال بدل الحذف).
/// </summary>
public class LineTemplate
{
    public int Id { get; set; }

    /// <summary>اسم القالب كما يظهر في القائمة (مثال: «القاهرة ← الإسكندرية ٨ ص»).</summary>
    public string Name { get; set; } = string.Empty;

    public string OriginCity { get; set; } = string.Empty;
    public string DestinationCity { get; set; } = string.Empty;

    /// <summary>وقت الانطلاق بتوقيت القاهرة بصيغة HH:mm.</summary>
    public string DepartureTime { get; set; } = "08:00";

    /// <summary>سعر تذكرة مقترح (0 = بلا اقتراح).</summary>
    public decimal TicketPrice { get; set; }

    /// <summary>المكتب صاحب القالب؛ فارغ = متاح لكل المكاتب.</summary>
    public int? OfficeId { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public DateTime? VoidedAtUtc { get; set; }
    public int? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }
}
