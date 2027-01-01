namespace CodeBus.Core.Domain;

/// <summary>
/// تنبيه وصول الحافلة أو تأخرها (أمر المالك ٢٦ ديسمبر — الفكرة ٤ من ست):
/// المكتب أو السائق يضغط «الحافلة وصلت» أو «تأخرت ٣٠ دقيقة» فيصل التنبيه لمكاتب الخط في الشاشة.
/// لاحقًا عند ربط GPS يُقترح الوصول تلقائيًا من الموقع بلا تغيير يدوي. لا حذف: الإلغاء بحالة.
/// </summary>
public class TripNotice
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public string? TripCode { get; set; }
    public string? LineName { get; set; }
    public int OfficeId { get; set; }
    public string? OfficeName { get; set; }

    /// <summary>arrived = الحافلة وصلت · delayed = تأخرت.</summary>
    public string Kind { get; set; } = "arrived";
    public int DelayMinutes { get; set; }
    public string? Note { get; set; }

    public DateTime AtUtc { get; set; }
    public int ByUserId { get; set; }
    public string? ByName { get; set; }

    /// <summary>live = قائم · canceled = ملغى بحالة (لا حذف).</summary>
    public string Status { get; set; } = "live";

    public string KindName => (Kind ?? "arrived") switch
    {
        "delayed" => DelayMinutes > 0 ? $"تأخرت {DelayMinutes} دقيقة" : "تأخرت",
        _ => "وصلت"
    };
}
