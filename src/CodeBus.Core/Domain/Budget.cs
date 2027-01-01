namespace CodeBus.Core.Domain;

/// <summary>
/// موازنة تقديرية (البند ١١): مبلغ مخطط لحساب مصروف في شهر معيّن (yyyy-MM).
/// تبدأ فارغة ويُملأها المالك من الشاشة، وتُقارَن بالمصروف الفعلي من اليومية.
/// </summary>
public class Budget
{
    public int Id { get; set; }
    public string Month { get; set; } = string.Empty; // yyyy-MM
    public string AccountCode { get; set; } = string.Empty;
    public decimal PlannedAmount { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}
