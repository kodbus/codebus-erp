using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الفحص التلقائي: الموعد ٦:٠٠ ص القاهرة، ولا يتكرر في نفس اليوم، ومقارنة التغيّرات (ظهر · تغيّر · اختفى).</summary>
public class HealthCheckTests
{
    private static HealthCheckService.Snapshot Snap(params (string Key, string Title, string State)[] items)
        => new(0, DateTime.UtcNow, "auto",
            items.Select(i => new HealthCheckService.Item(i.Key, i.Title, i.State, "تفصيل", null, null)).ToList());

    [Fact(DisplayName = "الفحص التلقائي: ٦:٠٠ ص ولا تكرار في اليوم، والموعد القادم صحيح")]
    public void Schedule()
    {
        var at5 = Fmt.FromCairo(new DateTime(2026, 12, 25, 5, 30, 0));
        Assert.False(HealthCheckService.ShouldRun(at5, null));

        var at7 = Fmt.FromCairo(new DateTime(2026, 12, 25, 7, 0, 0));
        Assert.True(HealthCheckService.ShouldRun(at7, null));

        var today6 = Fmt.FromCairo(new DateTime(2026, 12, 25, 6, 2, 0));
        Assert.False(HealthCheckService.ShouldRun(at7, today6));

        var yesterday6 = Fmt.FromCairo(new DateTime(2026, 12, 24, 6, 2, 0));
        Assert.True(HealthCheckService.ShouldRun(at7, yesterday6));

        Assert.Equal(new DateTime(2026, 12, 25, 6, 0, 0), Fmt.ToCairo(HealthCheckService.NextRunUtc(at5)));
        Assert.Equal(new DateTime(2026, 12, 26, 6, 0, 0), Fmt.ToCairo(HealthCheckService.NextRunUtc(at7)));
    }

    [Fact(DisplayName = "الفحص التلقائي: التغيّرات تُعرض (ظهر · تغيّرت حالته · اختفى) ولا شيء غيرها")]
    public void Diff()
    {
        var before = Snap(("db", "سلامة قاعدة البيانات", "ok"), ("posting", "ترحيل الخزينة", "ok"), ("fleet", "رخص وتأمين", "warn"));
        var now = Snap(("db", "سلامة قاعدة البيانات", "ok"), ("posting", "ترحيل الخزينة", "fail"), ("new", "فحص جديد", "warn"));

        var lines = HealthCheckService.Diff(before, now);
        Assert.Equal(3, lines.Count);
        Assert.Contains(lines, l => l.Contains("تغيّر") && l.Contains("ترحيل الخزينة"));
        Assert.Contains(lines, l => l.Contains("ظهر جديدًا") && l.Contains("فحص جديد"));
        Assert.Contains(lines, l => l.Contains("اختفى") && l.Contains("رخص وتأمين"));

        // لا تغيير = لا سطور
        Assert.Empty(HealthCheckService.Diff(before, before));
        // أول فحص = لا مقارنة
        Assert.Empty(HealthCheckService.Diff(null, now));
    }
}
