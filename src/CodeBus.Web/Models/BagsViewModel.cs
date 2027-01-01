namespace CodeBus.Web.Models;

/// <summary>تكتات الشنط: كل شنطة مسجَّلة على رحلة — الراكب والمقعد وعدد الشنط والمبلغ المحصَّل لها.</summary>
public sealed class BagsViewModel
{
    public int TripId { get; init; }
    public string LineName { get; init; } = string.Empty;
    public DateTime DepartureAtUtc { get; init; }
    public IReadOnlyList<BagLine> Rows { get; init; } = Array.Empty<BagLine>();

    public int TicketCount => Rows.Count;
    public int BagsTotal => Rows.Sum(r => r.Bags);
    public decimal AmountTotal => Rows.Sum(r => r.Amount);

    public sealed record BagLine(int TicketId, string TicketNumber, int SeatNumber, string PassengerName, int Bags, decimal Amount, string PayMethod, string Office);
}
