namespace CodeBus.Core.Domain;

/// <summary>
/// حركة في محفظة الوكيل (أمر المالك ٣٠ ديسمبر): إيداع يدخل الخزينة ويُقيَّد رصيدًا للوكيل (التزام علينا له)،
/// وسحب/تسوية تخرج من الخزينة برصيد متبقٍّ ولا رصيد سالب، وخصم مقابل كل تذكرة يبيعها.
/// السجل تراكمي: لا يُعدَّل صفّ ولا يُحذف؛ التصحيح بحركة معاكسة.
/// </summary>
public class AgentWalletEntry
{
    public int Id { get; set; }
    public int AgentId { get; set; }

    /// <summary>deposit إيداع · sale خصم مقابل تذكرة · withdraw سحب · settle تسوية · adjust تصحيح.</summary>
    public string Kind { get; set; } = "deposit";

    /// <summary>1 = زيادة رصيد الوكيل (إيداع) · 2 = نقص (خصم/سحب).</summary>
    public int Direction { get; set; } = 1;

    public decimal Amount { get; set; }
    public DateTime AtUtc { get; set; }
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public string ByUser { get; set; } = string.Empty;
    public int? OfficeId { get; set; }
    public int? TreasuryTransactionId { get; set; }

    public static string KindName(string? k) => k switch
    {
        "sale" => "خصم تذكرة",
        "withdraw" => "سحب",
        "settle" => "تسوية",
        "adjust" => "تصحيح",
        _ => "إيداع"
    };
}
