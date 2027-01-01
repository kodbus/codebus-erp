namespace CodeBus.Core.Services;

/// <summary>
/// تطبيع أرقام الهاتف قبل بناء روابط واتساب (أمر المالك ١ يناير ٢٠٢٧):
/// واتساب يحتاج الرقم بصيغة دولية بلا + وبلا صفر بادئ — وإلا قال «تعذّر العثور على رقم الهاتف».
/// 01021779883 · 0102 177 9883 · +201021779883 · 00201021779883 → 201021779883
/// </summary>
public static class WhatsAppNumber
{
    public const string CountryCode = "20";

    /// <summary>الرقم بصيغة دولية بلا + (مثال 201021779883)، أو null إن كان غير صالح.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var d = new string(raw.Where(char.IsDigit).ToArray());
        if (d.Length == 0) return null;
        if (d.StartsWith("00")) d = d[2..];                 // 0020… → 20…
        if (d.StartsWith(CountryCode))
        {
            // كما هو (20 + رقم محلي بلا صفر)
        }
        else if (d.StartsWith("0"))
        {
            d = CountryCode + d[1..];                       // 01021779883 → 201021779883
        }
        else if (d.Length <= 10)
        {
            d = CountryCode + d;                            // 1021779883 → 201021779883
        }
        else
        {
            return null;                                    // رقم دولي ليس مصريًا: لا نبني رابطًا خاطئًا
        }
        // رقم مصري صحيح: 20 + 10 أرقام يبدأ المحلي منها بـ 1
        if (d.Length != 12 || !d.StartsWith("20") || d[2] != '1') return null;
        return d;
    }

    /// <summary>رابط واتساب جاهز، أو null إن كان الرقم غير صالح (فلا يُفتح واتساب برقم خاطئ).</summary>
    public static string? Link(string? raw, string text)
    {
        var n = Normalize(raw);
        return n is null ? null : $"https://wa.me/{n}?text={Uri.EscapeDataString(text)}";
    }

    public static bool IsValid(string? raw) => Normalize(raw) is not null;
}
