namespace CodeBus.Web.Models;

/// <summary>فحص السلامة: قائمة فحوص يراها المالك بحالة كل واحدة (سليم · تنبيه · خطأ) وما يحتاج إصلاحًا.</summary>
public sealed class HealthViewModel
{
    public IReadOnlyList<Check> Checks { get; init; } = Array.Empty<Check>();
    public DateTime CheckedAtUtc { get; init; }
    public int OkCount => Checks.Count(c => c.State == "ok");
    public int WarnCount => Checks.Count(c => c.State == "warn");
    public int FailCount => Checks.Count(c => c.State == "fail");

    /// <summary>state: ok | warn | fail</summary>
    public sealed record Check(string Title, string State, string Detail, string? Link = null, string? LinkText = null);
}

/// <summary>صحة الشاشات: من قياس الخادم نفسه — أخطاء آخر الطلبات وأبطأ الصفحات.</summary>
public sealed class ScreenHealthViewModel
{
    public long TotalRequests { get; init; }
    public DateTime SinceUtc { get; init; }
    public int WindowSize { get; init; }
    public int Error5xx { get; init; }
    public int Error4xx { get; init; }
    public IReadOnlyList<Row> RecentErrors { get; init; } = Array.Empty<Row>();
    public IReadOnlyList<Row> Slowest { get; init; } = Array.Empty<Row>();

    public sealed record Row(string Path, string When, double Ms, int Status);
}
