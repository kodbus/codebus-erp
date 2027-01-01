namespace CodeBus.Core.Domain;

/// <summary>
/// جدول أسبوعي لرحلة: خط ووقت وحافلة وسائق وأيام أسبوع، ويولّد منه النظام رحلات الأسبوع.
/// التوليد لا يمسّ رحلة فيها حجوزات، ولا يعيد إنشاء رحلة أُلغيت، ولا يكرّر ما أُنشئ.
/// </summary>
public class TripSchedule
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string OriginCity { get; set; } = string.Empty;
    public string DestinationCity { get; set; } = string.Empty;
    public string LineName { get; set; } = string.Empty;

    /// <summary>وقت الانطلاق بتوقيت القاهرة "HH:mm".</summary>
    public string DepartureTime { get; set; } = "08:00";
    public int DurationMinutes { get; set; } = 120;
    public int BusId { get; set; }
    public int DriverId { get; set; }

    /// <summary>مشرف الرحلة (اختياري) — حقل من نموذج الجدول في القديمة.</summary>
    public int? SupervisorId { get; set; }

    /// <summary>عدد المقاعد المتفق عليه للجدول (صفر = عدد مقاعد الحافلة).</summary>
    public int SeatCapacity { get; set; }

    /// <summary>أجر السائق المتفق عليه، يُنسخ لكل رحلة يولّدها الجدول.</summary>
    public decimal DriverPay { get; set; }

    /// <summary>أجر أو بدل المشرف، يُنسخ لكل رحلة يولّدها الجدول.</summary>
    public decimal SupervisorPay { get; set; }

    /// <summary>أيام الأسبوع كقناع بتات: الأحد=1، الاثنين=2، الثلاثاء=4، الأربعاء=8، الخميس=16، الجمعة=32، السبت=64.</summary>
    public int DaysMask { get; set; }
    public decimal TicketPrice { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }
}
