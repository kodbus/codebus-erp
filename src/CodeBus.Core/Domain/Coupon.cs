namespace CodeBus.Core.Domain;

/// <summary>
/// البند ٦٦: كوبون خصم. لا يُحذف — يُوقف. والموقوف لا يُقبل عند البيع.
/// </summary>
public class Coupon
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    /// <summary>percent = نسبة من السعر · amount = مبلغ ثابت بالجنيه.</summary>
    public string Kind { get; set; } = "percent";
    public decimal Value { get; set; }
    public string? FromDate { get; set; }
    public string? ToDate { get; set; }
    /// <summary>أقصى عدد استخدامات كلي (0 = بلا حد).</summary>
    public int MaxUses { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static string KindName(string k) => k == "amount" ? "مبلغ ثابت" : "نسبة";
}
