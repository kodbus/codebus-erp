namespace CodeBus.Core.Domain;

/// <summary>
/// جهاز تتبّع eTrack مربوط بحافلة (أمر المالك ٢٧ ديسمبر): الربط بيد المالك من رقم اللوحة أو الـIMEI.
/// آخر قراءة تُحفظ هنا كي تُعرض بلا انتظار الـAPI.
/// المسافة الواردة من الجهاز GPS لا من عدّاد السيارة — تُعلَن كذلك في الشاشة.
/// </summary>
public class TrackingDevice
{
    public int Id { get; set; }
    /// <summary>رقم IMEI للجهاز (مفتاح القراءة من eTrack).</summary>
    public string Imei { get; set; } = string.Empty;
    /// <summary>اسم يظهر للمالك (مثل «باص 2729»).</summary>
    public string Label { get; set; } = string.Empty;
    /// <summary>رقم لوحة الحافلة كما هو في البرنامج.</summary>
    public string? BusNumber { get; set; }
    public int? VehicleId { get; set; }
    /// <summary>معرّف الجهاز في موقع eTrack نفسه (deviceid) — لازم لرابط المسار. يُدخله المالك من الموقع.</summary>
    public string? PortalDeviceId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime LinkedAtUtc { get; set; }
    public string? LinkedBy { get; set; }

    public DateTime? LastSyncUtc { get; set; }
    public DateTime? GpsTimeUtc { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int? SpeedKmh { get; set; }
    public int? Course { get; set; }
    /// <summary>1 تشغيل · 0 إطفاء · -1 لا حالة.</summary>
    public int? AccStatus { get; set; }
    public int? Battery { get; set; }
    /// <summary>1 لم يتصل · 2 متصل · 3 منتهي · 4 غير متصل · 5 محجوب.</summary>
    public int? DataStatus { get; set; }
    /// <summary>مسافة الجهاز بالأمتار (−1 لا مسافة).</summary>
    public long? MileageM { get; set; }
    public long? TodayMileageM { get; set; }
    public string? FuelLiters { get; set; }
    /// <summary>آخر خطأ من الـAPI كما وصل (مثل 10007 صلاحية).</summary>
    public string? LastError { get; set; }

    /// <summary>عدّاد البداية كما يكتبه المالك مرة واحدة (كم) — يُضاف إلى ما نعدّه، ويبقى فارغًا إن لم يُكتب.</summary>
    public double? StartOdometerKm { get; set; }

    /// <summary>حالة مشتقّة من القراءة الحيّة: متحرك · واقف والمحرك شغّال · واقف · منقطع.</summary>
    public string? LiveStatus { get; set; }

    public double? MileageKm => MileageM is > 0 ? Math.Round(MileageM.Value / 1000.0, 1) : null;
    public bool IsOnline => DataStatus == 2;
}
