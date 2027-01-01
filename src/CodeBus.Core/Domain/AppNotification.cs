namespace CodeBus.Core.Domain;

/// <summary>
/// إشعار راكب: يُسجَّل عند فتح واتساب برسالة جاهزة، ليظهر في مركز الإشعارات بحالته.
/// واتساب لا يعطي إشعار تسليم، فالحالة تصف ما نعرفه: فُتح واتساب أو تعذّر الفتح.
/// </summary>
public class AppNotification
{
    public int Id { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    /// <summary>ticket · change · reminder · bulk</summary>
    public string Kind { get; set; } = "ticket";
    public int? TicketId { get; set; }
    public int? TripId { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Channel { get; set; } = "whatsapp";
    /// <summary>opened · failed</summary>
    public string Status { get; set; } = "opened";
    public string Message { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
}
