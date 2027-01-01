namespace CodeBus.Core.Domain;

/// <summary>
/// نوع ضريبة (البند ٧): الاسم والنسبة والحساب المحاسبي. تبدأ الشاشة فارغة —
/// لا نسبة مفروضة من الكود، والقرار للمالك ومحاسبه.
/// </summary>
public class TaxType
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal RatePercent { get; set; }
    /// <summary>حساب الضريبة في دليل الحسابات (يُقيَّد دائنًا عند البيع).</summary>
    public string AccountCode { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
