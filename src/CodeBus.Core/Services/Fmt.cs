using System.Globalization;

namespace CodeBus.Core.Services;

/// <summary>
/// عرض التاريخ والوقت بتوقيت القاهرة، بصيغة ١٢ ساعة (ص/م)، وأرقام غربية.
/// يُستخدم في الشاشات وفي الاختبارات معًا.
/// </summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly TimeZoneInfo CairoTz = ResolveCairo();

    private static TimeZoneInfo ResolveCairo()
    {
        foreach (var id in new[] { "Africa/Cairo", "Egypt Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("Cairo-Fallback", TimeSpan.FromHours(2), "توقيت القاهرة", "توقيت القاهرة");
    }

    public static DateTime ToCairo(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), CairoTz);

    public static DateTime FromCairo(DateTime local)
        => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), CairoTz);

    public static string Date(DateTime utc) => ToCairo(utc).ToString("dd/MM/yyyy", Inv);

    public static string Time12(DateTime utc)
    {
        var local = ToCairo(utc);
        var hour = ((local.Hour + 11) % 12) + 1;
        var suffix = local.Hour < 12 ? "ص" : "م";
        return $"{hour:00}:{local.Minute:00} {suffix}";
    }

    public static string DateTime12(DateTime utc) => $"{Date(utc)} - {Time12(utc)}";

    /// <summary>وقت التذكرة (HH:mm) كما أُدخل — فارغ أو غير صالح يعني «وقت الرحلة».</summary>
    public static string? NormalizeTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var t = raw.Trim();
        if (TimeOnly.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            return parsed.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>وقت بصيغة 12 ساعة من نص HH:mm (مثال: 20:00 ← 08:00 م).</summary>
    public static string Time12Of(string hhmm)
    {
        if (TimeOnly.TryParse(hhmm, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t))
        {
            var hour = ((t.Hour + 11) % 12) + 1;
            return $"{hour:00}:{t.Minute:00} {(t.Hour < 12 ? "ص" : "م")}";
        }
        return hhmm;
    }

    /// <summary>وقت التذكرة إن وُجد، وإلا وقت الرحلة (القديمة: btime يتقدّم على وقت الرحلة).</summary>
    public static string Time12Of(string? ticketTime, DateTime tripDepartureUtc)
        => string.IsNullOrWhiteSpace(ticketTime) ? Time12(tripDepartureUtc) : Time12Of(ticketTime!);

    /// <summary>ساعة الحضور = وقت التحرك − ٣٠ دقيقة، وسطر «الحضور 09:30 م · التحرك 10:00 م».</summary>
    public static string BoardingClock(string? ticketTime, DateTime tripDepartureUtc)
    {
        TimeOnly move;
        if (!string.IsNullOrWhiteSpace(ticketTime)
            && TimeOnly.TryParse(ticketTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            move = parsed;
        else
            move = TimeOnly.FromDateTime(ToCairo(tripDepartureUtc));
        var board = move.AddMinutes(-30);
        string T(TimeOnly t) => $"{((t.Hour + 11) % 12) + 1:00}:{t.Minute:00} {(t.Hour < 12 ? "ص" : "م")}";
        return $"الحضور {T(board)} · التحرك {T(move)}";
    }

    /// <summary>وقت الحضور وحده بصيغة 12 ساعة (التحرك − ٣٠ دقيقة).</summary>
    public static string BoardingTime12(string? ticketTime, DateTime tripDepartureUtc)
    {
        TimeOnly move;
        if (!string.IsNullOrWhiteSpace(ticketTime)
            && TimeOnly.TryParse(ticketTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            move = parsed;
        else
            move = TimeOnly.FromDateTime(ToCairo(tripDepartureUtc));
        var board = move.AddMinutes(-30);
        return $"{((board.Hour + 11) % 12) + 1:00}:{board.Minute:00} {(board.Hour < 12 ? "ص" : "م")}";
    }

    public static string BoardingLine(string? ticketTime, DateTime tripDepartureUtc)
        => "الحضور " + BoardingClock(ticketTime, tripDepartureUtc);
    /// <summary>مدة بالكلام العربي: ساعتين · نصف ساعة · 45 دقيقة · ساعة و30 دقيقة.</summary>
    public static string ArabicSpan(TimeSpan span)
    {
        var total = (int)Math.Round(Math.Abs(span.TotalMinutes));
        if (total == 0) return "0 دقيقة";
        if (total == 30) return "نصف ساعة";
        var h = total / 60;
        var m = total % 60;
        static string Hours(int n) => n switch { 0 => "", 1 => "ساعة", 2 => "ساعتين", <= 10 => n + " ساعات", _ => n + " ساعة" };
        static string Minutes(int n) => n switch { 0 => "", 1 => "دقيقة", 2 => "دقيقتين", <= 10 => n + " دقائق", _ => n + " دقيقة" };
        var parts = new[] { Hours(h), Minutes(m) }.Where(x => x.Length > 0).ToArray();
        return string.Join(" و", parts);
    }


    public static string Money(decimal value) => value.ToString("#,##0.00", Inv) + " ج.م";

    /// <summary>
    /// طريقة الدفع كما سُجّلت فعليًا على التذكرة (طلب المالك ٢٤ ديسمبر): توزيع المبالغ على الطرق.
    /// تذكرة بطريقة واحدة تُعرض باسمها، ومتعددة الطرق تُعرض «200.00 نقدي + 170.00 محفظة».
    /// وإن لم تُسجَّل أي طريقة (تذاكر قديمة بلا تفصيل) تُعرض «غير مسجّلة» ولا نخترع قيمة.
    /// </summary>
    public static string PaySplit(decimal cash, decimal wallet, decimal insta, decimal sub)
    {
        var parts = new List<string>();
        if (cash > 0.004m) parts.Add($"{Money(cash)} نقدي");
        if (wallet > 0.004m) parts.Add($"{Money(wallet)} محفظة");
        if (insta > 0.004m) parts.Add($"{Money(insta)} إنستاباي");
        if (sub > 0.004m) parts.Add($"{Money(sub)} اشتراك");
        return parts.Count == 0 ? "غير مسجّلة" : string.Join(" + ", parts);
    }

    public static string Num(decimal value) => value.ToString("#,##0.##", Inv);

    public static string Int(int value) => value.ToString("#,##0", Inv);

    /// <summary>يقرأ تاريخًا (yyyy-MM-dd) ووقتًا (HH:mm) بتوقيت القاهرة ويعيدهما UTC.</summary>
    public static bool TryParseCairo(string? date, string? time, out DateTime utc)
    {
        utc = default;
        if (!DateTime.TryParseExact((date ?? "").Trim(), "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d)) return false;
        var t = TimeSpan.Zero;
        var raw = (time ?? "").Trim();
        if (raw.Length == 0) raw = "00:00";
        if (!TimeSpan.TryParseExact(raw, new[] { @"hh\:mm", @"h\:mm" }, Inv, out t)) return false;
        if (t < TimeSpan.Zero || t >= TimeSpan.FromDays(1)) return false;
        var local = d.Date + t;
        utc = FromCairo(local);
        return true;
    }

    public static string DateInputValue(DateTime utc) => ToCairo(utc).ToString("yyyy-MM-dd", Inv);

    public static string TimeInputValue(DateTime utc) => ToCairo(utc).ToString("HH:mm", Inv);

    /// <summary>اسم اليوم بالعربية كما في القديمة (dayName).</summary>
    public static string DayName(DateTime utc)
    {
        var d = ToCairo(utc).DayOfWeek;
        return d switch
        {
            DayOfWeek.Saturday => "السبت",
            DayOfWeek.Sunday => "الأحد",
            DayOfWeek.Monday => "الاثنين",
            DayOfWeek.Tuesday => "الثلاثاء",
            DayOfWeek.Wednesday => "الأربعاء",
            DayOfWeek.Thursday => "الخميس",
            _ => "الجمعة"
        };
    }
}
