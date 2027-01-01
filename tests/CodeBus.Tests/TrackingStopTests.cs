using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل فكرة المالك ٥ (٢٨ ديسمبر): تقرير التوقفات من عيّنات الموقع — سكون داخل نصف قطر ومدّة ≥ ٥ دقائق،
/// والعيّنة المتحركة تقطع التتابع. لا يخترع توقفًا من عيّنة واحدة ولا من حركة.
/// </summary>
public class TrackingStopTests
{
    [Fact(DisplayName = "٥: التوقف يُستنتج من سكون ≥ ٥ دقائق، والحركة تقطعه، والعيّنة الواحدة لا تُحسب توقفًا")]
    public void Stops_From_Samples()
    {
        var t0 = new DateTime(2026, 12, 28, 6, 0, 0, DateTimeKind.Utc);
        var samples = new List<(DateTime, double, double, int?)>
        {
            // واقفة ٨ دقائق في نفس النقطة (أقل من ١٥٠ مترًا)
            (t0, 26.5560, 31.6920, 0),
            (t0.AddMinutes(3), 26.55601, 31.69201, 0),
            (t0.AddMinutes(8), 26.55602, 31.69202, 0),
            // تتحرك
            (t0.AddMinutes(12), 26.5700, 31.7000, 60),
            (t0.AddMinutes(20), 26.6000, 31.7200, 55),
            // توقف ثانٍ ٦ دقائق
            (t0.AddMinutes(30), 26.6100, 31.7300, 0),
            (t0.AddMinutes(36), 26.6101, 31.7301, 0),
            // عيّنة واقفة منفردة (دقيقة واحدة) — لا تُحسب
            (t0.AddMinutes(45), 26.6200, 31.7400, 0)
        };

        var stops = TrackingStopService.ComputeStops(samples);
        Assert.Equal(2, stops.Count);
        Assert.Equal(8, stops[0].Minutes);
        Assert.Equal(6, stops[1].Minutes);
        Assert.True(stops[0].FromUtc < stops[1].FromUtc);

        // عيّنة واحدة واقفة ⇒ لا توقف
        Assert.Empty(TrackingStopService.ComputeStops(new (DateTime, double, double, int?)[ ] { (t0, 26.5, 31.6, 0) }));

        // كلها متحركة ⇒ لا توقف
        Assert.Empty(TrackingStopService.ComputeStops(new (DateTime, double, double, int?)[]
        {
            (t0, 26.5, 31.6, 70), (t0.AddMinutes(5), 26.6, 31.7, 70)
        }));

        // المسافة بين نقطتين معروفة تقريبًا (القاهرة ← الجيزة ~ ٥ كم)
        var meters = TrackingStopService.Meters(30.0444, 31.2357, 30.0131, 31.2089);
        Assert.InRange(meters, 3500, 4500);
    }
}
