namespace CodeBus.Core.Domain;

/// <summary>
/// طلب دعم من المكتب (أمر المالك ٢٦ ديسمبر — الفكرة ٦ من ست): زر في المكتب يرسل للمكتب الرئيسي
/// حالة عاجلة مع رقم الرحلة والراكب ونص المشكلة، ويُسجَّل في السجل. لا حذف: الإغلاق بحالة.
/// </summary>
public class SupportRequest
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string? OfficeName { get; set; }
    public int? TripId { get; set; }
    public string? TripCode { get; set; }
    public string? PassengerName { get; set; }
    public string? Problem { get; set; }
    public string? Phone { get; set; }

    /// <summary>open / answered / closed — لا حذف.</summary>
    public string Status { get; set; } = "open";
    public DateTime AtUtc { get; set; }
    public int ByUserId { get; set; }
    public string? ByName { get; set; }
    public DateTime? AnsweredAtUtc { get; set; }
    public string? AnsweredByName { get; set; }
    public string? Answer { get; set; }

    public string StatusName => (Status ?? "open") switch
    {
        "answered" => "تم الرد",
        "closed" => "مغلق",
        _ => "مفتوح"
    };
}
