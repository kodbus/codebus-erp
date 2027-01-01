using System.Collections.Concurrent;

namespace CodeBus.Web.Infrastructure;

/// <summary>
/// حدّ محاولات دفع الجلسة: ٢٠ محاولة في الساعة لكل مصدر (أمر main ٢٨ ديسمبر).
/// سبب القفل: نقطة الدفع بلا مفتاح، فالرمز نفسه هو إثبات الهوية — والحدّ يمنع أن تصير النقطة مدخلًا للتخمين أو الإغراق.
/// </summary>
public sealed class PushRateLimiter
{
    public const int MaxPerHour = 20;

    private readonly ConcurrentDictionary<string, Queue<DateTime>> _hits = new(StringComparer.OrdinalIgnoreCase);

    public bool Allow(string source, DateTime nowUtc)
    {
        var q = _hits.GetOrAdd(source, _ => new Queue<DateTime>());
        lock (q)
        {
            var floor = nowUtc.AddHours(-1);
            while (q.Count > 0 && q.Peek() < floor) q.Dequeue();
            if (q.Count >= MaxPerHour) return false;
            q.Enqueue(nowUtc);
            return true;
        }
    }

    public int Count(string source, DateTime nowUtc)
    {
        if (!_hits.TryGetValue(source, out var q)) return 0;
        lock (q)
        {
            var floor = nowUtc.AddHours(-1);
            while (q.Count > 0 && q.Peek() < floor) q.Dequeue();
            return q.Count;
        }
    }
}
