namespace CodeBus.Core.Domain;

/// <summary>سجل صيانة لحافلة: نوعها وتكلفتها والعداد والموعد القادم، ويتبع مكتب الحافلة.</summary>
public class BusMaintenance
{
    public int Id { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    public DateTime Date { get; set; }
    public string Type { get; set; } = "عام";
    public decimal Cost { get; set; }
    public int? OdometerKm { get; set; }
    public DateTime? NextDate { get; set; }
    public int? NextKm { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }

    /// <summary>أنواع الصيانة الخمسة كما في القديمة (MT_DEF) وبمددها الافتراضية بالأيام.</summary>
    /// <summary>
    /// قائمة الفحص الثابتة (أمر المالك ٢٨ ديسمبر): تسعة بنود بأسمائها النصية ومددها.
    /// الأسماء لا يكتبها الموظف بيده حتى لا تختلف التسميات بين الشاشات.
    /// </summary>
    public static readonly (string Name, int Days)[] DefaultTypes =
    {
        ("تغيير زيت", 90), ("تغيير فلاتر", 90), ("فحص فرامل", 30), ("فحص إطارات", 180),
        ("فحص مياه", 30), ("فحص تكييف", 90), ("فحص سير", 90), ("فحص إضاءة", 30), ("فحص موتور عام", 30)
    };

    /// <summary>الأنواع الظاهرة في النماذج والتنبيهات (القديمة: mtTypes).</summary>
    public static readonly string[] Types = DefaultTypes.Select(t => t.Name).ToArray();

    /// <summary>أنواع قديمة كانت تُستخدم قبل توحيد القائمة (تظهر في السجلات القديمة فقط).</summary>
    public static readonly string[] LegacyNames = { "إطارات", "فحص عام" };

    /// <summary>أنواع كانت مستخدمة قبل التوحيد — تُبقى للسجلات القديمة ولا تظهر في النماذج.</summary>
    public static readonly string[] ArchiveTypes = { "زيت وفلاتر", "فرامل", "محرك", "كهرباء", "تكييف", "عام" };

    // ── الإبطال بدل الحذف (قرار المالك): السجل يبقى، ويُستبعد من المجاميع والتقارير ──
    /// <summary>وقت الإبطال (UTC) — NULL = سجل ساري.</summary>
    public DateTime? VoidedAtUtc { get; set; }
    public int? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>ملغى: يظهر في الشاشة مشطوبًا ولا يُحتسب في أي مجموع ولا في تنبيه الصيانة القادمة.</summary>
    public bool IsVoided => VoidedAtUtc is not null;
}
