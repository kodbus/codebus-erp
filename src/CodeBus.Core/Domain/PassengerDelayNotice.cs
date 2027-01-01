namespace CodeBus.Core.Domain;

/// <summary>إشعار راكب بتأخر رحلته (البند ١٠): يُحضَّر آليًا عند تسجيل التأخر، ويُسجَّل الإبلاغ بيد الموظف.</summary>
public class PassengerDelayNotice
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public string? TripCode { get; set; }
    public string? LineName { get; set; }
    public int TicketId { get; set; }
    public int SeatNumber { get; set; }
    public string? PassengerName { get; set; }
    public string? Phone { get; set; }
    public int DelayMinutes { get; set; }
    public string? Message { get; set; }
    public DateTime AtUtc { get; set; }
    public DateTime? NotifiedAtUtc { get; set; }
    public string? NotifiedByName { get; set; }
    public int ByUserId { get; set; }
    public string? ByName { get; set; }
}
