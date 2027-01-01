namespace CodeBus.Core.Domain;

/// <summary>
/// حجز إلكتروني ذاتي من العميل (قرار المالك ٣١ ديسمبر): يختار رحلة ومقعدًا من هاتفه، يُحجز المقعد
/// ٣٠ دقيقة، يدفع على محفظة الشركة ويكتب رقم العملية، ثم **لا تصدر التذكرة إلا بضغطة إنسان**.
/// رقم العملية للتدقيق فقط وليس دليل دفع.
/// </summary>
public class OnlineBooking
{
    public int Id { get; set; }

    /// <summary>كود قصير يقرأه العميل ويبحث به الموظف.</summary>
    public string Code { get; set; } = string.Empty;

    public int TripId { get; set; }
    public int SeatNumber { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;

    /// <summary>المبلغ المطلوب (سعر المقعد وقت الحجز).</summary>
    public decimal Amount { get; set; }

    /// <summary>رقم عملية الدفع الذي كتبه العميل — للتدقيق فقط.</summary>
    public string? PaymentRef { get; set; }

    /// <summary>awaiting_payment | paid_pending | confirmed | rejected | expired</summary>
    public string Status { get; set; } = "awaiting_payment";

    /// <summary>معرّف الحجز المؤقت في جدول الحجوزات المؤقتة — يُحرَّر بانتهاء المدة أو بالرفض.</summary>
    /// <summary>محطة الصعود (أمر المالك ٣١ ديسمبر): تُحفظ في الحجز وتنتقل إلى التذكرة عند التأكيد.</summary>
    public int? BoardStationId { get; set; }
    /// <summary>محطة النزول.</summary>
    public int? AlightStationId { get; set; }
    /// <summary>اسم محطة الصعود كما ظهر للعميل وقت الحجز (يبقى مقروءًا لو تغيّر اسم المحطة بعدها).</summary>
    /// <summary>آخر ٤ أرقام من الرقم الذي حوّل منه العميل (أمر المالك ٣١ ديسمبر) — للمطابقة في المكتب.</summary>
    public string? PayerLast4 { get; set; }
    public string? BoardStationName { get; set; }
    public string? AlightStationName { get; set; }
    public int? HoldId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public int? ConfirmedByUserId { get; set; }
    public string? ConfirmedBy { get; set; }
    public string? RejectReason { get; set; }
    public int? TicketId { get; set; }

    public static readonly string[] Statuses = { "awaiting_payment", "paid_pending", "confirmed", "rejected", "expired" };

    public static string StatusAr(string s) => s switch
    {
        "awaiting_payment" => "بانتظار الدفع",
        "paid_pending" => "مدفوع بانتظار التأكيد",
        "confirmed" => "مؤكد",
        "rejected" => "مرفوض",
        "expired" => "انتهت المدة",
        _ => s
    };
}
