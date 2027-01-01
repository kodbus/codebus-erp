namespace CodeBus.Core.Domain;

/// <summary>
/// طلب مقعد من مكتب آخر (أمر المالك ٢٦ ديسمبر — الفكرة ٣ من ست): مكتب يطلب عدد مقاعد في رحلة
/// تخص مكتبًا آخر، والطرف الثاني يقبل أو يرفض. عند القبول يُحجز المقعد باسم المكتب الطالب
/// ويُسجَّل المبلغ في خزنته هو، ويظهر الطلب في سجل الطرفين. لا حجز بلا قبول، ولا يُغيَّر حجز قائم.
/// **لا حذف**: الإلغاء بحالة.
/// </summary>
public class SeatRequest
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public string? TripCode { get; set; }

    /// <summary>المكتب الطالب (يُحجز له ويدفع في خزنته).</summary>
    public int FromOfficeId { get; set; }
    public string? FromOfficeName { get; set; }

    /// <summary>المكتب المالك للرحلة (يقبل أو يرفض).</summary>
    public int ToOfficeId { get; set; }
    public string? ToOfficeName { get; set; }

    public int Count { get; set; }
    public string? PassengerName { get; set; }
    public string? Note { get; set; }

    /// <summary>pending / accepted / rejected / canceled.</summary>
    public string Status { get; set; } = "pending";

    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }

    public DateTime? DecidedAtUtc { get; set; }
    public string? DecidedByName { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>أرقام التذاكر التي صدرت عند القبول (CSV).</summary>
    public string? TicketNumbers { get; set; }
    /// <summary>قيمة التذاكر التي على المكتب الطالب لمكتب الرحلة (بلا عمولة).</summary>
    public decimal Amount { get; set; }

    /// <summary>تسوية المستحق: متى ومن — بلا حذف، والقيدان المتقابلان في اليومية.</summary>
    public DateTime? SettledAtUtc { get; set; }
    public string? SettledByName { get; set; }
    public string? SettlementRef { get; set; }

    public string StatusCode => string.IsNullOrWhiteSpace(Status) ? "pending" : Status!;

    public static string StatusName(string? s) => (s ?? "pending") switch
    {
        "accepted" => "مقبول",
        "rejected" => "مرفوض",
        "canceled" => "ملغى",
        _ => "بانتظار الرد"
    };
}
