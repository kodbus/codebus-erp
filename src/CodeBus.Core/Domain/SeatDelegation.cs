namespace CodeBus.Core.Domain;

/// <summary>
/// سوق المقاعد بين المكاتب (قرار المالك ٢٥ ديسمبر): مكتب صاحب الرحلة يفتح **كرسيًا محددًا** لمكتب آخر
/// ليبيعه. الفتح دائم بلا رجوع تلقائي، والمكتب الثاني يعيده بضغطة فتزول حقوقه،
/// وكل فتح وإعادة يُسجَّل: من فتحه، لمن، ومتى، ومن أعاده. المال كله لمكتب المكتب الذي باع.
/// </summary>
public class SeatDelegation
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int SeatNumber { get; set; }

    /// <summary>مكتب الرحلة (صاحب الكرسي).</summary>
    public int FromOfficeId { get; set; }
    public string FromOfficeName { get; set; } = string.Empty;

    /// <summary>المكتب الذي أُفتح له الكرسي.</summary>
    public int ToOfficeId { get; set; }
    public string ToOfficeName { get; set; } = string.Empty;

    /// <summary>open / returned.</summary>
    public string Status { get; set; } = "open";

    public int OpenedByUserId { get; set; }
    public string OpenedByName { get; set; } = string.Empty;
    public DateTime OpenedAtUtc { get; set; }

    public int? ReturnedByUserId { get; set; }
    public string? ReturnedByName { get; set; }
    public DateTime? ReturnedAtUtc { get; set; }

    public string? Note { get; set; }
    public string Reference { get; set; } = string.Empty;
}
