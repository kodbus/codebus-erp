namespace CodeBus.Core.Domain;

/// <summary>حافلة مستقلة برقمها وعدد كراسيها ونوعها، وتتبع مكتبًا.</summary>
public class Bus
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public int SeatCapacity { get; set; }
    public string BusType { get; set; } = "عادية";
    public int OfficeId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>الطراز كما في شاشة الأسطول القديمة.</summary>
    public string? Model { get; set; }

    /// <summary>انتهاء رخصة الحافلة (تاريخ فقط).</summary>
    public DateTime? LicenceExpiry { get; set; }

    /// <summary>انتهاء تأمين الحافلة (تاريخ فقط).</summary>
    public DateTime? InsuranceExpiry { get; set; }

    /// <summary>قراءة عداد الكيلومترات الحالية (كم) — القديمة: b.km.</summary>
    public int? OdometerKm { get; set; }

    /// <summary>قراءة العداد عند آخر صيانة (كم) — القديمة: b.kmLastMaint.</summary>
    public int? KmLastMaintenance { get; set; }

    /// <summary>رقم اللوحة المعدنية (فارغ = غير مسجَّل).</summary>
    public string? PlateNumber { get; set; }

    /// <summary>مركز التكلفة الذي تُحمَّل عليه مصروفات هذه الحافلة.</summary>
    public string? CostCenter { get; set; }

    /// <summary>رقم الأتوبيس/الكارت عند بتروآب لتفويل السولار — فارغ يعني غير مسجَّل.</summary>
    public string? TrackingProviderId { get; set; }

    /// <summary>اسم جهة التفويل. فارغ = لا ربط.</summary>
    public string? TrackingProvider { get; set; }

    /// <summary>رقم الأتوبيس عند بتروآب (تفويل السولار) — مستقل عن رقم جهاز التتبع.</summary>
    public string? PetroappBusId { get; set; }

    /// <summary>وقت تسجيل رقم الأتوبيس عند بتروآب.</summary>
    public DateTime? TrackingLinkedAtUtc { get; set; }

    public static readonly string[] Types = { "عادية", "مكيفة", "VIP", "ميني باص" };
}
