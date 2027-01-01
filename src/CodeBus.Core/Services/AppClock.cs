namespace CodeBus.Core.Services;

public interface IAppClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IAppClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}

/// <summary>ساعة ثابتة للاختبارات فقط.</summary>
public sealed class FixedClock : IAppClock
{
    public FixedClock(DateTime utcNow) => UtcNow = utcNow;
    public DateTime UtcNow { get; set; }
}
