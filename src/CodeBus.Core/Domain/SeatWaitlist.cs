namespace CodeBus.Core.Domain;

/// <summary>
/// قائمة انتظار المقاعد (قرار المالك ٢٥ ديسمبر): راكب على رحلة ممتلئة يُسجَّل بالترتيب،
/// ويُعرض عليه أول مقعد يُتحرِّر. لا حذف: الإلغاء يغيّر الحالة فقط.
/// </summary>
public class SeatWaitlist
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int OfficeId { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string PassengerPhone { get; set; } = string.Empty;
    public int Seats { get; set; } = 1;
    /// <summary>waiting | offered | converted | cancelled</summary>
    public string Status { get; set; } = "waiting";
    public string? Note { get; set; }
    public int? OfferedSeat { get; set; }
    public DateTime? OfferedAtUtc { get; set; }
    public int? TicketId { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public string? CloseReason { get; set; }
}
