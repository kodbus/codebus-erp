using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تنبيه «شارفت على الامتلاء» (أمر المالك ٢٥ ديسمبر): الحد ٩٠٪ افتراضيًا،
/// والرحلة تُعدّ ممتلئة عند بلوغ السعة، ولا تنبيه تحت الحد.
/// </summary>
public class SeatAlertTests
{
    [Fact(DisplayName = "المستويات: تحت الحد ok · عند الحد almost · عند السعة full")]
    public void Levels()
    {
        Assert.Equal("ok", SeatAlert.Level(10, 50));
        Assert.Equal("ok", SeatAlert.Level(44, 50));      // ٨٨٪
        Assert.Equal("almost", SeatAlert.Level(45, 50));   // ٩٠٪
        Assert.Equal("almost", SeatAlert.Level(49, 50));
        Assert.Equal("full", SeatAlert.Level(50, 50));
        Assert.Equal("full", SeatAlert.Level(51, 50));     // لا يتجاوز السعة
        Assert.Equal("ok", SeatAlert.Level(0, 0));         // بلا سعة
    }

    [Fact(DisplayName = "النص: عدد المقاعد المتبقية يظهر في التنبيه")]
    public void Labels()
    {
        Assert.Equal("", SeatAlert.Label(10, 50));
        Assert.Equal("شارفت على الامتلاء — بقي 5", SeatAlert.Label(45, 50));
        Assert.Equal("ممتلئة", SeatAlert.Label(50, 50));
        // حد مخصص
        Assert.Equal("almost", SeatAlert.Level(8, 10, 80));
        Assert.Equal("ok", SeatAlert.Level(8, 10, 95));
    }
}
