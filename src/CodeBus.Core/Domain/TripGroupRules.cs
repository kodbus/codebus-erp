namespace CodeBus.Core.Domain;

/// <summary>
/// قوائم المالك للمجموعات (أمر المالك ٢:١٨ ص، ١ يناير): مدن الصعيد ومدن القاهرة.
/// الاشتقاق من مدينة الانطلاق فقط، ولا يُخمَّن غيرها: ما ليس في القائمتين يبقى «غير محددة».
/// </summary>
public static class TripGroupRules
{
    public static readonly string[] SaidCities =
    {
        "سوهاج", "المراغة", "جهينة", "طهطا", "شطورة", "طما", "كردوس", "صدفا",
        "أبوتيج", "ابوتيج", "البداري", "ساحل سليم"
    };

    public static readonly string[] CairoCities =
    {
        "زهراء مدينة نصر", "مدينة نصر", "السلام", "المرج", "الوايلي", "الترعة", "رمسيس",
        "منشية ناصر", "جسر السويس", "الجيزة", "المنيب", "15 مايو", "صقر قريش", "المعصرة"
    };

    /// <summary>مجموعة مدينة الانطلاق: said / cairo / null (غير محددة).</summary>
    public static string? Derive(string? city)
    {
        var c = (city ?? string.Empty).Trim();
        if (c.Length == 0) return null;
        if (SaidCities.Contains(c)) return "said";
        if (CairoCities.Contains(c)) return "cairo";
        return null;
    }

    public static string Label(string? group) => group == "said" ? "الصعيد" : group == "cairo" ? "القاهرة" : "غير محددة";

    public static string BadgeClass(string? group) => group == "said" ? "badge badge-said" : group == "cairo" ? "badge badge-cairo" : "badge badge-muted";

    /// <summary>يطبّع قيمة اختارها المستخدم: said/cairo أو اشتقاق تلقائي عند الفراغ.</summary>
    public static string? Normalize(string? value, string? originCity)
    {
        var v = (value ?? string.Empty).Trim();
        if (v == "said" || v == "cairo") return v;
        return Derive(originCity);
    }
}
