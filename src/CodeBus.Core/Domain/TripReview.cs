namespace CodeBus.Core.Domain;

/// <summary>
/// تقييم الراكب (قرار المالك ٢٥ ديسمبر): رمز على التذكرة يفتح صفحة تقييم عامة بلا تسجيل دخول —
/// نجوم للرحلة والسائق والمكتب وملاحظة اختيارية. لا يظهر اسم الراكب في التقرير، والتقييم واحد لكل رمز.
/// </summary>
public class TripReview
{
    public int Id { get; set; }

    /// <summary>رمز عشوائي يظهر في رابط التقييم على التذكرة (لا يكشف رقم التذكرة).</summary>
    public string Token { get; set; } = string.Empty;

    public int TicketId { get; set; }
    public string TicketNumber { get; set; } = string.Empty;
    public int TripId { get; set; }
    public string TripLine { get; set; } = string.Empty;
    public int? DriverId { get; set; }
    public string? DriverName { get; set; }
    public int OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }

    /// <summary>١ إلى ٥ — صفر يعني لم يُقيَّم بعد.</summary>
    public int TripRating { get; set; }
    public int DriverRating { get; set; }
    public int OfficeRating { get; set; }
    public string? Note { get; set; }

    // ——— تعديل المالك ٢٥ ديسمبر (251459440 · 251471656 · 251472857): خمسة بنود في صفحة واحدة ———

    /// <summary>تقييم موظف الحجز الذي أصدر التذكرة (١–٥، صفر = لم يُقيَّم).</summary>
    public int EmployeeRating { get; set; }
    public string? EmployeeNote { get; set; }
    public DateTime? EmployeeRatedAtUtc { get; set; }

    public string? DriverNote { get; set; }
    public DateTime? DriverRatedAtUtc { get; set; }

    /// <summary>اسم ورقم من قيّم/اشتكى — للإدارة والمالك فقط، لا يظهر في الصفحة العامة.</summary>
    public string? ReviewerName { get; set; }
    public string? ReviewerPhone { get; set; }

    /// <summary>بيان الشكوى (نص إلزامي) وصورتها الاختيارية — تصل في سجل الشكاوى.</summary>
    public string? ComplaintText { get; set; }
    public string? ComplaintPhoto { get; set; }
    public DateTime? ComplaintAtUtc { get; set; }
}
