using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على ترتيب لوحة التحكم كما في القديمة (dash.js): نفس البطاقات بنفس الترتيب والتسميات.
/// </summary>
public class DashboardParityTests
{
    private static string View()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Web", "Views", "Home", "Index.cshtml");
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "لوحة التحكم: البطاقات والتسميات وترتيبها كما في القديمة")]
    public void Home_Matches_Old_Order()
    {
        var full = View();
        // نتجاهل سطر العنوان العلوي (ViewData) ونفحص جسم الصفحة فقط
        var text = full.Substring(full.IndexOf("<div class=\"card", StringComparison.Ordinal));
        var order = new[]
        {
            "تنبيهات",
            "رحلات اليوم",
            "المجموعة",
            "الخزنة العام",
            "🎫 حجز", "💸 مصروف",
            "لوحة التحكم",
            "رحلات اليوم", "ركاب اليوم", "تذاكر بيعت اليوم", "مقاعد متاحة اليوم",
            "ملخص حجز", "المحصَّل", "المتبقي على الركاب", "الملغاة", "مقاعد اليوم",
            "أرقام اليوم", "محصّل التذاكر", "وارد", "منصرف", "صافي اليوم",
            "تحصيل اليوم", "مصروفات اليوم", "إيراد الشهر", "صافي الشهر",
            "الرحلات الخارجية هذا الشهر", "رحلات مستحقة",
            "تحصيل التذاكر آخر 7 أيام", "إشغال اليوم",
            "الرحلات القادمة"
        };
        var last = -1;
        foreach (var label in order)
        {
            var at = text.IndexOf(label, last + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, "ناقص في الشاشة: " + label);
            Assert.True(at > last, "خارج الترتيب: " + label);
            last = at;
        }
        Assert.Contains("لا توجد رحلات اليوم. أنشئ رحلة.", text);
        // صف الأزرار بعد الجدول وقبل العنوان
        Assert.True(text.IndexOf("الخزنة العام", StringComparison.Ordinal) < text.IndexOf("لوحة التحكم", StringComparison.Ordinal));
        Assert.Contains("لا توجد رحلات قادمة.", text);
        // بطاقات الموبايل فوق الجدولين كما في القديمة
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, "class=\"trcards\"").Count);
        Assert.Contains("فتح ›", text);
    }
}
