namespace CodeBus.Core.Domain;

/// <summary>
/// موافقة على خصم فوق السقف (بند الموافقات): طلب يحمل العملية كاملة (رحلة · مقعد · راكب · سعر قبل وبعد · سبب)،
/// والموافقة على هذه العملية وحدها. أي تغيير في المقعد أو السعر أو الرحلة يُبطلها.
/// تُستهلك مرة واحدة عند الإصدار، ولا يعتمد أحد طلبه.
/// </summary>
public class DiscountApproval
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public string TripCode { get; set; } = string.Empty;
    public int SeatNumber { get; set; }
    public string PassengerName { get; set; } = string.Empty;
    public string? PassengerPhone { get; set; }
    public decimal PriceBefore { get; set; }
    public decimal PriceAfter { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal DiscountPercent { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int OfficeId { get; set; }
    public int RequestedByUserId { get; set; }
    public string RequestedByName { get; set; } = string.Empty;
    public DateTime RequestedAtUtc { get; set; }
    /// <summary>pending · approved · rejected · withdrawn · used</summary>
    public string Status { get; set; } = "pending";
    public int? DecidedByUserId { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }
    public DateTime? UsedAtUtc { get; set; }
    public int? TicketId { get; set; }

    public static string StatusName(string s) => s switch
    {
        "approved" => "موافَق",
        "rejected" => "مرفوض",
        "withdrawn" => "مسحوب",
        "used" => "استُخدم",
        _ => "معلّق"
    };
}
