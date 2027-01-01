using CodeBus.Web.Infrastructure;
using Xunit;

namespace CodeBus.Tests;

/// <summary>قفل: عدّاد أداء الخادم يجمع الطلبات ويحسب المتوسط وأبطأ الصفحات بلا فقد.</summary>
public class PerfTrackerTests
{
    private static PerfSample S(string path, double ms) => new(path, ms, DateTime.UtcNow, 200);

    [Fact(DisplayName = "عدّاد الأداء: العدد الكلي والمتوسط وأبطأ الصفحات")]
    public void Summary_Aggregates()
    {
        var t = new PerfTracker();
        t.Add(S("/Trips", 100));
        t.Add(S("/Trips", 300));
        t.Add(S("/Tickets/Search", 50));
        var s = t.Summary();
        Assert.Equal(3, s.TotalRequests);
        Assert.Equal(150.0, s.AvgMs, 1);
        Assert.Equal(3, s.WindowSize);
        Assert.Equal("/Trips", s.Slowest[0].Path);
        Assert.Equal(2, s.Slowest[0].Count);
        Assert.Equal(200.0, s.Slowest[0].AvgMs, 1);
        Assert.Equal(300.0, s.Slowest[0].MaxMs, 1);
    }

    [Fact(DisplayName = "عدّاد الأداء: الحلقة لا تتجاوز السقف والعدد الكلي يستمر")]
    public void Ring_Wraps()
    {
        var t = new PerfTracker();
        for (var i = 0; i < 700; i++) t.Add(S("/Home/Index", i));
        var s = t.Summary();
        Assert.Equal(700, s.TotalRequests);
        Assert.Equal(600, s.WindowSize);
        Assert.Single(s.Slowest);
    }

    [Fact(DisplayName = "عدّاد الأداء: بلا قياسات يعطي أصفارًا بلا انفجار")]
    public void Empty_Is_Zero()
    {
        var s = new PerfTracker().Summary();
        Assert.Equal(0, s.TotalRequests);
        Assert.Equal(0, s.AvgMs);
        Assert.Empty(s.Slowest);
    }
}
