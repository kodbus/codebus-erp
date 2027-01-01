namespace CodeBus.Core.Services;

/// <summary>
/// يوم التشغيل للرحلات (قاعدة المالك ٢٨ ديسمبر): لا يُقفل عمل الرحلة عند منتصف الليل.
/// الحجز والتعامل عليها يبقى مفتوحًا حتى ٢:٠٠ صباحًا من اليوم التالي أو حتى الإغلاق اليدوي،
/// أيّهما أسبق — فحساب «رحلات اليوم» يبدأ من يوم العمل لا من منتصف الليل.
/// </summary>
public static class OperationalDay
{
    /// <summary>الساعة التي ينتهي عندها عمل اليوم السابق إن لم تُغلق الرحلة يدويًّا.</summary>
    public const int TripCloseHour = 2;

    /// <summary>تاريخ بداية يوم التشغيل (بتوقيت القاهرة): اليوم نفسه، أو اليوم السابق قبل الساعة ٢.</summary>
    public static DateTime TripDayStart(DateTime cairoNow)
        => cairoNow.Hour < TripCloseHour ? cairoNow.Date.AddDays(-1) : cairoNow.Date;

    /// <summary>نهاية يوم التشغيل = بداية اليوم التالي (حصريًا).</summary>
    public static DateTime TripDayEnd(DateTime cairoNow) => TripDayStart(cairoNow).AddDays(1);

    /// <summary>هل تقع اللحظة داخل يوم تشغيل الرحلة الحالي؟</summary>
    public static bool InTripDay(DateTime momentCairo, DateTime cairoNow)
        => momentCairo >= TripDayStart(cairoNow) && momentCairo < TripDayEnd(cairoNow);
}
