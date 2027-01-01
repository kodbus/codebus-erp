namespace CodeBus.Core.Domain;

/// <summary>
/// عملة (البند ٩): الجنيه المصري هو العملة الأساسية الوحيدة الآن.
/// كل مبالغ البرنامج بالعملة الأساسية؛ وإضافة عملة لاحقًا لا تغيّر أرقام القوائم القائمة.
/// </summary>
public class Currency
{
    public int Id { get; set; }
    public string Code { get; set; } = "EGP";
    public string Name { get; set; } = "جنيه مصري";
    /// <summary>العملة الأساسية التي تُسجَّل بها كل القيود — واحدة فقط.</summary>
    public bool IsBase { get; set; }
    /// <summary>سعر التحويل إلى العملة الأساسية (الأساسية = 1).</summary>
    public decimal RateToBase { get; set; } = 1m;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
