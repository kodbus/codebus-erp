namespace CodeBus.Core.Domain;

/// <summary>
/// أصل ثابت (البند ٨): حافلة أو مبنى أو معدة أو جهاز. الإهلاك قسط ثابت شهري،
/// ويبدأ من شهر تسجيل الأصل داخل البرنامج — لا إهلاك رجعي لأشهر سابقة.
/// </summary>
public class FixedAsset
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = FixedAssetCategories.Bus;
    public decimal Cost { get; set; }
    /// <summary>تاريخ التسجيل داخل البرنامج — منه يبدأ الإهلاك.</summary>
    public DateTime RegisteredAtUtc { get; set; }
    public int OfficeId { get; set; }
    /// <summary>آخر شهر رُحّل إهلاكه بصيغة yyyy-MM.</summary>
    public string? LastDepreciatedMonth { get; set; }
    /// <summary>مجموع ما رُحّل من إهلاك حتى الآن.</summary>
    public decimal AccumulatedDepreciation { get; set; }
    public bool IsActive { get; set; } = true;
    public int CreatedByUserId { get; set; }
}

public static class FixedAssetCategories
{
    public const string Bus = "bus";
    public const string Building = "building";
    public const string Equipment = "equipment";
    public const string Computer = "computer";

    public static readonly (string Key, string Name, int DefaultRatePercent)[] All =
    {
        (Bus, "حافلات", 20),
        (Building, "مباني", 5),
        (Equipment, "معدات وأثاث", 25),
        (Computer, "أجهزة حاسب", 33)
    };

    public static string NameOf(string key) => All.FirstOrDefault(c => c.Key == key).Name ?? key;
}
