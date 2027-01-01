namespace CodeBus.Core.Domain;

/// <summary>
/// خطاب ضمان (البند ١٢): التزام محتمل على الشركة لصالح جهة.
/// يبقى التزامًا قائمًا حتى **يُحرَّر من البنك**، ولو تجاوز تاريخ انتهائه —
/// لأن البنك قد يمدّده أو يبقى المبلغ محتجزًا. لا إغلاق تلقائي.
/// </summary>
public class LetterOfGuarantee
{
    public int Id { get; set; }
    public string Bank { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string Beneficiary { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime IssuedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    /// <summary>حساب الضمان في دليل الحسابات (اختياري).</summary>
    public string? AccountCode { get; set; }
    public string? Notes { get; set; }
    /// <summary>تاريخ التحرير من البنك — بوجوده يخرج الخطاب من الالتزامات.</summary>
    public DateTime? ReleasedAt { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public bool IsReleased => ReleasedAt is not null;
    public bool IsExpired(DateTime todayCairo) => !IsReleased && ExpiresAt.Date < todayCairo.Date;

    public string StatusName(DateTime todayCairo)
    {
        if (IsReleased) return "مُحرَّر";
        if (IsExpired(todayCairo)) return "منتهٍ — ينتظر التحرير";
        if ((ExpiresAt.Date - todayCairo.Date).TotalDays <= 30) return "قارب الانتهاء";
        return "قائم";
    }
}
