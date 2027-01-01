using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل قاعدة المالك ٢٨ ديسمبر: عمل الرحلة والحجز عليها لا ينتهي عند منتصف الليل،
/// بل عند ٢:٠٠ صباحًا من اليوم التالي أو الإغلاق اليدوي أيّهما أسبق.
/// </summary>
public class OperationalDayTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "يوم عمل الرحلة: قبل ٢ صباحًا يبقى يوم الأمس")]
    public void TripDay_Keeps_Yesterday_Before_2am()
    {
        // ١٢:٣٧ ص — يوم العمل هو ٢٧/١٢
        Assert.Equal(new DateTime(2026, 12, 27), OperationalDay.TripDayStart(new DateTime(2026, 12, 28, 0, 37, 0)));
        Assert.Equal(new DateTime(2026, 12, 28), OperationalDay.TripDayEnd(new DateTime(2026, 12, 28, 0, 37, 0)));
        // ١:٥٩ ص — لا يزال يوم ٢٧
        Assert.Equal(new DateTime(2026, 12, 27), OperationalDay.TripDayStart(new DateTime(2026, 12, 28, 1, 59, 0)));
        // ٢:٠٠ ص — يبدأ يوم ٢٨
        Assert.Equal(new DateTime(2026, 12, 28), OperationalDay.TripDayStart(new DateTime(2026, 12, 28, 2, 0, 0)));
        // ٨:٠٠ م — يوم ٢٨
        Assert.Equal(new DateTime(2026, 12, 28), OperationalDay.TripDayStart(new DateTime(2026, 12, 28, 20, 0, 0)));
        // رحلة ٢٧/١٢ ٨ م لا تزال داخل يوم العمل الساعة ١٢:٣٧ ص
        Assert.True(OperationalDay.InTripDay(new DateTime(2026, 12, 27, 20, 0, 0), new DateTime(2026, 12, 28, 0, 37, 0)));
        Assert.False(OperationalDay.InTripDay(new DateTime(2026, 12, 27, 20, 0, 0), new DateTime(2026, 12, 28, 2, 5, 0)));
    }

    [Fact(DisplayName = "شاشة الرحلات تحسب «اليوم» بيوم العمل لا بمنتصف الليل")]
    public void Trips_Screen_Uses_Operational_Day()
    {
        var ctl = Read("Controllers", "TripsController.cs");
        Assert.Contains("OperationalDay.TripDayStart(", ctl);
        Assert.Contains("OperationalDay.TripCloseHour", ctl);
        Assert.DoesNotContain("var cairoToday = Fmt.ToCairo(nowUtc).Date;", ctl);
    }
}
