namespace CodeBus.Core.Domain;

/// <summary>باقة اشتراك: مدة بالأشهر وسعر ورصيد رحلات، وتُستخدم عند بيع الاشتراك.</summary>
public class SubscriptionPackage
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Months { get; set; } = 1;
    public decimal Price { get; set; }
    public int Trips { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }

    public static readonly string[] MonthNames = { "شهري", "ربع سنوي", "نصف سنوي", "سنوي" };

    public static string MonthLabel(int months) => months switch
    {
        1 => "شهري",
        3 => "ربع سنوي",
        6 => "نصف سنوي",
        12 => "سنوي",
        _ => months + " شهر"
    };
}

/// <summary>
/// اشتراك عميل: باقة بمدة ورصيد رحلات. المبلغ يدخل الخزينة مرة واحدة عند البيع،
/// ورصيد الرحلات يُخصم عند كل حجز، والإلغاء يردّ قيمة الرحلات المتبقية من الخزينة.
/// </summary>
public class Subscription
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public int? PackageId { get; set; }
    public string PackageName { get; set; } = string.Empty;
    public int Months { get; set; } = 1;
    public decimal Price { get; set; }
    public int Trips { get; set; }
    public int Used { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }

    /// <summary>حالة الاشتراك المخزّنة: active أو cancelled أو refunded. الباقي (ينتهي قريبًا/منتهٍ/مستنفد) محسوب.</summary>
    public string Status { get; set; } = "active";

    public string? Terms { get; set; }
    public string? PaymentMethod { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public decimal RefundAmount { get; set; }
    public int? TreasuryTransactionId { get; set; }

    public int TripsLeft => Math.Max(0, Trips - Used);
}
