namespace CodeBus.Core.Services;

/// <summary>
/// البند ٤٦ — باركود الميزان: يفكّ ملصق الميزان إلى كود الصنف والوزن أو السعر.
/// الصيغة ليست واحدة عند كل ميزان، لذلك كل أجزائها إعدادات (البادئة · خانات الصنف · خانات القيمة · وزن أم سعر)،
/// ولا يُفترض شيء من عندنا: ما لا يطابق الصيغة المضبوطة يُرفض برسالة تسمّي السبب.
/// </summary>
public static class ScaleBarcode
{
    public sealed record Parsed(string Code, decimal Value, bool IsWeight, string Raw);

    /// <param name="barcode">ما قرأه الماسح.</param>
    /// <param name="prefix">بادئة الملصق (رقم واحد أو أكثر) التي تميّز ملصقات الميزان.</param>
    /// <param name="codeDigits">عدد خانات كود الصنف بعد البادئة.</param>
    /// <param name="valueDigits">عدد خانات الوزن أو السعر.</param>
    /// <param name="valueIsWeight">true = الوزن بالجرام، false = السعر بالجنيه (بالقرش).</param>
    /// <param name="checkDigit">هل الملصق ينتهي برقم تحقق EAN-13؟</param>
    public static bool TryParse(string? barcode, string? prefix, int codeDigits, int valueDigits, bool valueIsWeight,
        bool checkDigit, out Parsed? parsed, out string error)
    {
        parsed = null;
        error = string.Empty;
        var raw = (barcode ?? string.Empty).Trim();
        if (raw.Length < 6) { error = "الباركود قصير جدًا."; return false; }
        if (!raw.All(char.IsDigit)) { error = "الباركود يحوي حروفًا أو رموزًا، والملصق أرقام فقط."; return false; }

        var p = (prefix ?? string.Empty).Trim();
        if (p.Length == 0) { error = "بادئة ملصق الميزان غير مضبوطة في الإعدادات."; return false; }
        if (!raw.StartsWith(p, StringComparison.Ordinal))
        {
            error = $"الباركود لا يبدأ ببادئة الميزان «{p}»، فهو ليس ملصق ميزان.";
            return false;
        }
        if (codeDigits <= 0 || valueDigits <= 0) { error = "عدد خانات الصنف أو القيمة غير مضبوط."; return false; }

        var expected = p.Length + codeDigits + valueDigits + (checkDigit ? 1 : 0);
        if (raw.Length != expected)
        {
            error = $"طول الباركود {raw.Length} لا يطابق الصيغة المضبوطة ({expected}).";
            return false;
        }
        if (checkDigit && !CheckDigitOk(raw))
        {
            error = "رقم التحقق في آخر الباركود غير صحيح — غالبًا قراءة ناقصة.";
            return false;
        }

        var body = raw.Substring(p.Length);
        var code = body.Substring(0, codeDigits);
        var valueText = body.Substring(codeDigits, valueDigits);
        if (!decimal.TryParse(valueText, out var value))
        {
            error = "خانات الوزن/السعر غير رقمية.";
            return false;
        }
        // الوزن بالجرام يُعرض بالكيلو، والسعر بالقرش يُعرض بالجنيه.
        var shown = valueIsWeight ? Math.Round(value / 1000m, 3) : Math.Round(value / 100m, 2);
        if (shown <= 0) { error = "الوزن أو السعر في الملصق صفر."; return false; }

        parsed = new Parsed(code, shown, valueIsWeight, raw);
        return true;
    }

    /// <summary>رقم تحقق EAN-13: مجموع الخانات بوزن 1 و3 ثم الرقم المكمّل للعشرة.</summary>
    public static bool CheckDigitOk(string digits)
    {
        if (digits.Length != 13) return false;
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var d = digits[i] - '0';
            sum += (i % 2 == 0) ? d : d * 3;
        }
        var check = (10 - (sum % 10)) % 10;
        return check == digits[12] - '0';
    }

    /// <summary>رقم تحقق EAN-13 لأي 12 خانة (يُستخدم في الاختبارات وفي توليد الملصقات).</summary>
    public static string WithCheckDigit(string twelve)
    {
        if (twelve.Length != 12) return twelve;
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var d = twelve[i] - '0';
            sum += (i % 2 == 0) ? d : d * 3;
        }
        var check = (10 - (sum % 10)) % 10;
        return twelve + check;
    }
}
