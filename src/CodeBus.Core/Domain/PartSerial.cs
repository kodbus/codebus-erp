namespace CodeBus.Core.Domain;

/// <summary>
/// رقم تسلسلي لوحدة واحدة من صنف مُتتبَّع (البند ٤٥). لا يُحذف سطر: حالته تتغيّر (متاح · صادر · ملغى)
/// والسجل يبقى للتدقيق.
/// </summary>
public class PartSerial
{
    public int Id { get; set; }
    public int PartId { get; set; }
    public string Serial { get; set; } = string.Empty;
    /// <summary>available · issued · void</summary>
    public string Status { get; set; } = "available";
    public string? Note { get; set; }
    public DateTime AddedAtUtc { get; set; }

    public static string StatusName(string s) => s switch
    {
        "issued" => "صادر",
        "void" => "ملغى",
        _ => "متاح"
    };
}
