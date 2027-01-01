namespace CodeBus.Core.Domain;

/// <summary>
/// مسودة حجز (البند ١٩، أمر المالك ٢٧ ديسمبر): يحفظ الموظف ما كتبه في شاشة البيع ويعود إليه.
/// **لا تُصدر تذكرة، ولا تحجز مقعدًا، ولا تمسّ الخزينة ولا أي مبلغ** — نصٌّ محفوظ لصاحبه وحده،
/// ويُحذف تلقائيًا بعد ٢٤ ساعة.
/// </summary>
public class BookingDraft
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int TripId { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string? PassengerPhone { get; set; }
    public string? Seats { get; set; }
    public decimal? Paid { get; set; }
    public string? Note { get; set; }
    public DateTime SavedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}
