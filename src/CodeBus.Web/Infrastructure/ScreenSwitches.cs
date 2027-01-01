namespace CodeBus.Web.Infrastructure;

/// <summary>
/// مفاتيح إظهار الشاشات (أمر المالك ٣١ ديسمبر: «و احذف شاشة الكاشير»).
/// تعطيل قابل للرجوع لا محو: الكود كله باقٍ، والرجوع بتغيير القيمة إلى true وحده.
/// </summary>
public static class ScreenSwitches
{
    /// <summary>شاشة «الكاشير بالباركود» (/Scan). أُخفيت من القوائم وأُوقف مسارها — تعمل عند إرجاعها إلى true.</summary>
    public const bool BarcodeCashier = false;
}
