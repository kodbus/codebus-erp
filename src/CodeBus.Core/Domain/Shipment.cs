namespace CodeBus.Core.Domain;

/// <summary>شحنة بين موقفين: مرسل ومستلم وأجرة الشحن.</summary>
public class Shipment
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public string SenderPhone { get; set; } = string.Empty;
    public string ReceiverName { get; set; } = string.Empty;
    public string ReceiverPhone { get; set; } = string.Empty;
    public int? FromStationId { get; set; }
    public int? ToStationId { get; set; }
    public int Pieces { get; set; } = 1;
    public decimal Amount { get; set; }
    public bool IsPaid { get; set; }
    public string? Note { get; set; }
    public DateTime AtUtc { get; set; }
    public int? OfficeId { get; set; }
    public int UserId { get; set; }

    /// <summary>الرحلة التي تحمل الشحنة (أمر المالك ٣٠ ديسمبر: الشحنات على الرحلات).</summary>
    public int? TripId { get; set; }

    /// <summary>من يدفع الشحن: sender أو receiver.</summary>
    public string? PayerKind { get; set; }

    /// <summary>تعريفة الشحن المتفق عليها (قد تختلف عن Amount إن كان المبلغ مسددًا جزئيًّا).</summary>
    public decimal? Fare { get; set; }

    /// <summary>البند ٦٤: حالة الشحنة — registered · loaded · delivered. الفارغ يُقرأ «مسجّلة».</summary>
    public string? Status { get; set; }
    public DateTime? LoadedAtUtc { get; set; }
    public string? LoadedBy { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }
    public string? DeliveredBy { get; set; }
    /// <summary>الرجوع عن آخر خطوة: قيد عكسي بسبب محفوظ — البوليصة تبقى ولا تُحذف.</summary>
    public DateTime? StatusUndoneAtUtc { get; set; }
    public string? StatusUndoneReason { get; set; }

    /// <summary>إبطال البوليصة (طلب المالك ٢٧ ديسمبر): تبقى أثرًا بسبب وفاعل ووقت، وتخرج من القوائم والعدّاد — لا حذف.</summary>
    public DateTime? VoidedAtUtc { get; set; }
    public int? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>أمانة بضاعة التاجر (اختياري) — قيمة يصرّح بها المرسل. لا تُفرض على بوليصة قديمة.</summary>
    public decimal? TrustAmount { get; set; }

    /// <summary>رمز تتبع عام للشحنة (بلا تسجيل دخول) — لا يكشف أرقامًا داخلية ولا بيانات شخصية.</summary>
    public string? TrackToken { get; set; }

    /// <summary>وصول الشحنة إلى موقف الوصول (أمر المالك ٣٠ ديسمبر) — زر من المكتب لا تلقائيًا.</summary>
    public DateTime? ArrivedAtUtc { get; set; }
    public string? ArrivedBy { get; set; }

    /// <summary>مشكلة على الشحنة (أمر المالك ٣٠ ديسمبر): تُسجَّل بسبب مكتوب، وتُحلّ بزر فتعود الحالة السابقة.</summary>
    public DateTime? ProblemAtUtc { get; set; }
    public string? ProblemBy { get; set; }
    public string? ProblemNote { get; set; }
    /// <summary>الحالة التي كانت قبل تسجيل المشكلة، لتعود عند حلها.</summary>
    public string? ProblemPrevStatus { get; set; }

    /// <summary>رحلة التحميل (طلب المالك ٢٦ ديسمبر): أي رحلة حُمّلت عليها الشحنة، لتنبيه ما لم يُسلَّم بعد وصولها.</summary>
    public int? LoadTripId { get; set; }

    /// <summary>من استلم فعلًا عند التسليم — قد يختلف عن المستلم المسجَّل عند الشحن.</summary>
    public string? ReceivedByName { get; set; }
    public string? ReceivedByPhone { get; set; }

    public string StatusCode => string.IsNullOrWhiteSpace(Status) ? "registered" : Status!;

    public static string StatusName(string? s) => (s ?? "registered") switch
    {
        "loaded" => "محمّلة",
        "arrived" => "وصلت",
        "problem" => "مشكلة",
        "delivered" => "مسلَّمة",
        _ => "مسجّلة"
    };
}
