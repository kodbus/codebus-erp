namespace CodeBus.Web.Infrastructure;

/// <summary>عيّنة قياس واحدة: مسار الطلب وزمن تنفيذه على الخادم.</summary>
public sealed record PerfSample(string Path, double Ms, DateTime AtUtc, int Status);

/// <summary>ملخص القياس لبطاقة الأداء: الإجمالي والمتوسط وأبطأ الصفحات.</summary>
public sealed record PerfRow(string Path, int Count, double AvgMs, double MaxMs);

public sealed record PerfSummary(long TotalRequests, double AvgMs, double P95Ms, DateTime SinceUtc, int WindowSize, IReadOnlyList<PerfRow> Slowest);

/// <summary>
/// قياس زمن تنفيذ الطلبات على الخادم نفسه (لا جهاز المستخدم): حلقة ذاكرة صغيرة فقط،
/// بلا أي كتابة في قاعدة البيانات وبلا أي عمل إضافي على مسار الطلب غير ساعة توقيت.
/// </summary>
public sealed class PerfTracker
{
    private const int Capacity = 600;
    private readonly PerfSample?[] _buffer = new PerfSample?[Capacity];
    private readonly object _gate = new();
    private int _next;
    private long _count;

    public DateTime StartedAtUtc { get; } = DateTime.UtcNow;

    public void Add(PerfSample sample)
    {
        lock (_gate)
        {
            _buffer[_next] = sample;
            _next = (_next + 1) % Capacity;
            _count++;
        }
    }

    public long TotalRequests { get { lock (_gate) return _count; } }

    /// <summary>أحدث العيّنات، الأحدث أولًا.</summary>
    public IReadOnlyList<PerfSample> Recent()
    {
        lock (_gate)
        {
            var take = (int)Math.Min(_count, Capacity);
            var list = new List<PerfSample>(take);
            for (var i = 0; i < take; i++)
            {
                var idx = (_next - 1 - i + Capacity * 2) % Capacity;
                if (_buffer[idx] is { } s) list.Add(s);
            }
            return list;
        }
    }

    public PerfSummary Summary(int slowest = 5)
    {
        var recent = Recent();
        if (recent.Count == 0)
            return new PerfSummary(TotalRequests, 0, 0, StartedAtUtc, 0, Array.Empty<PerfRow>());

        var times = recent.Select(x => x.Ms).OrderBy(x => x).ToArray();
        var p95 = times[Math.Min(times.Length - 1, (int)Math.Floor(times.Length * 0.95))];
        var rows = recent
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PerfRow(g.Key, g.Count(), Math.Round(g.Average(x => x.Ms), 1), Math.Round(g.Max(x => x.Ms), 1)))
            .OrderByDescending(r => r.AvgMs)
            .ThenByDescending(r => r.Count)
            .Take(slowest)
            .ToList();
        return new PerfSummary(TotalRequests, Math.Round(times.Average(), 1), Math.Round(p95, 1), StartedAtUtc, recent.Count, rows);
    }
}
