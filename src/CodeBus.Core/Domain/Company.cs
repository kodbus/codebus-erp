namespace CodeBus.Core.Domain;

/// <summary>
/// شركة (البند ١٠): شركة واحدة الآن، والبنية تسمح بالإضافة بدفاتر مستقلة.
/// كل قيد يُختم بشركته؛ والقوائم تُفلتر بشركة عند الطلب، فلا تختلط أرقام شركتين.
/// </summary>
public class Company
{
    public int Id { get; set; }
    public string Code { get; set; } = "MAIN";
    public string Name { get; set; } = "الشركة";
    /// <summary>الشركة الأساسية التي تُختم بها القيود افتراضيًا.</summary>
    public bool IsBase { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
