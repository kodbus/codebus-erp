using CodeBus.Web.Controllers;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل طلب الحاج محمود (٢٨ ديسمبر): رحلة اليوم تبقى ظاهرة في «تتبّع الحافلة» حتى ١٠:٠٠ ص
/// من اليوم التالي، ولا تختفي عند منتصف الليل.
/// </summary>
public class TrackingWindowTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "نافذة التتبّع: بعد منتصف الليل تشمل رحلات الأمس حتى ١٠ صباحًا")]
    public void Window_Includes_Yesterday_Before_10am()
    {
        // ١٢:٣٧ ص — يجب أن تبدأ النافذة من أول ٢٧/١٢ (٢٦/١٢ ٢٢:٠٠ عالمي)
        Assert.Equal(new DateTime(2026, 12, 26, 22, 0, 0, DateTimeKind.Utc),
            TrackingController.TrackingWindowStartUtc(new DateTime(2026, 12, 28, 0, 37, 0)));
        // ٩:٥٩ ص — لا تزال تشمل الأمس
        Assert.Equal(new DateTime(2026, 12, 26, 22, 0, 0, DateTimeKind.Utc),
            TrackingController.TrackingWindowStartUtc(new DateTime(2026, 12, 28, 9, 59, 0)));
        // ١٠:٠٠ ص — تنتهي مهلة الأمس
        Assert.Equal(new DateTime(2026, 12, 27, 22, 0, 0, DateTimeKind.Utc),
            TrackingController.TrackingWindowStartUtc(new DateTime(2026, 12, 28, 10, 0, 0)));
        // ٣:٠٠ م — اليوم وحده
        Assert.Equal(new DateTime(2026, 12, 27, 22, 0, 0, DateTimeKind.Utc),
            TrackingController.TrackingWindowStartUtc(new DateTime(2026, 12, 28, 15, 0, 0)));
    }

    [Fact(DisplayName = "شاشة التتبّع تستخدم النافذة الجديدة وتعلنها للمستخدم")]
    public void Tracking_Screen_Uses_Window()
    {
        var ctl = Read("Controllers", "TrackingController.cs");
        Assert.Contains("TrackingWindowStartUtc(Fmt.ToCairo(DateTime.UtcNow))", ctl);
        Assert.DoesNotContain("todayCairo.AddHours(-2)", ctl);
        var view = Read("Views", "Tracking", "Index.cshtml");
        Assert.Contains("حتى ١٠:٠٠ صباحًا", view);
    }
}
