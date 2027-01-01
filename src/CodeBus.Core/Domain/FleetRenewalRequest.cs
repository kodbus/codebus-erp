namespace CodeBus.Core.Domain;

/// <summary>حالة طلب تجديد رخصة/تأمين (البند ٢٢).</summary>
public enum RenewalStatus { Open = 1, Done = 2, Cancelled = 3 }

/// <summary>
/// طلب تجديد رخصة أو تأمين (البند ٢٢ من قائمة الفجوات): يُفتح على مستند أسطول قائم أو مباشرة على حافلة،
/// ويُتابَع حتى الإنجاز — فيُسجَّل تاريخ الإنجاز ويمكن تحديث تاريخ انتهاء المستند الجديد.
/// </summary>
public class FleetRenewalRequest
{
    public int Id { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    /// <summary>المستند المرتبط (رخصة/تأمين) إن وُجد.</summary>
    public int? DocumentId { get; set; }
    /// <summary>النوع: رخصة حافلة · تأمين حافلة · فحص فني …</summary>
    public string Kind { get; set; } = "رخصة حافلة";
    /// <summary>تاريخ الانتهاء الحالي (يُنسخ من المستند إن وُجد).</summary>
    public DateTime? CurrentExpiry { get; set; }
    public RenewalStatus Status { get; set; } = RenewalStatus.Open;
    public DateTime RequestedAtUtc { get; set; }
    public int RequestedByUserId { get; set; }
    public DateTime? DoneAtUtc { get; set; }
    public int? DoneByUserId { get; set; }
    /// <summary>تاريخ الانتهاء الجديد بعد التجديد.</summary>
    public DateTime? NewExpiry { get; set; }
    public string? Note { get; set; }
}
