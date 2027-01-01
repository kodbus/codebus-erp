namespace CodeBus.Core.Domain;

/// <summary>
/// كاميرا في شاشة «الكاميرات» (أمر المالك ٣٠ ديسمبر): اسم يعدّله المالك ورابط يفتحه.
/// الأسماء في قاعدة البيانات لا في الكود، ويُمكن إضافة مدخل جديد لاحقًا.
/// </summary>
public class Camera
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>رابط الكاميرا أو صفحة جهاز التسجيل. فارغ = لم يُضف بعد.</summary>
    public string? Url { get; set; }

    /// <summary>
    /// اسم ملف صورة رمز UniEase (QR) المرفوعة من الشاشة — ملف محفوظ في App_Data/cameraqr.
    /// فارغ = لا رمز لهذا المدخل. طلب المالك ٣١ ديسمبر: موظف على هاتف جديد يمسح الرمز من شاشة أخرى.
    /// </summary>
    public string? QrImage { get; set; }

    /// <summary>عدد الكاميرات داخل هذا الجهاز (اختياري) — كما يظهر في تطبيق UniEase.</summary>
    public int? CameraCount { get; set; }

    /// <summary>
    /// آخر صورة وصلت من جهاز التسجيل عبر وكيل المكتب (اسم الملف في App_Data/camerasnap).
    /// فارغ = لا وكيل مركَّب بعد. طلب المالك ٣١ ديسمبر: يريد أن يرى الصورة داخل البرنامج.
    /// </summary>
    public string? LiveImage { get; set; }

    /// <summary>وقت وصول آخر صورة (UTC) — يُعرض «آخر صورة قبل …» ولا يُدّعى اتصال حيّ.</summary>
    public DateTime? LiveAtUtc { get; set; }

    /// <summary>
    /// رابط بث HLS المباشر لهذا المدخل (من وكيل المكتب عبر النفق)، مثل https://xxx/live/1/index.m3u8.
    /// فارغ = لا بث مباشر، وتبقى الصورة آخر صورة فقط. طلب المالك ٣١ ديسمبر: بث مباشر عند الطلب.
    /// </summary>
    public string? StreamUrl { get; set; }
    public int Sort { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
