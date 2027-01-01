using System.Data.Common;
using System.Threading;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CodeBus.Core.Data;

/// <summary>
/// عدّاد أوامر القاعدة لكل طلب (أمر main ٢٥ ديسمبر: قياس عدد الاستعلامات والرحلات قبل أي إصلاح).
/// يعدّ كل أمر يُنفَّذ على القاعدة داخل الطلب الحالي، ويُصفَّر عند بداية كل طلب.
/// </summary>
public static class DbCommandCounter
{
    private static int _count;

    /// <summary>يضبطه الويب ليحفظ العدّاد في سياق الطلب (HttpContext.Items).</summary>
    public static Action<int>? Sink;

    public static int Current => Volatile.Read(ref _count);

    public static void Reset()
    {
        Interlocked.Exchange(ref _count, 0);
        Sink?.Invoke(0);
    }

    public static void Increment()
    {
        var n = Interlocked.Increment(ref _count);
        Sink?.Invoke(n);
    }
}

/// <summary>يعترض تنفيذ أوامر EF ويزيد العدّاد.</summary>
public sealed class CountingInterceptor : DbCommandInterceptor
{
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    { DbCommandCounter.Increment(); return base.ReaderExecuting(command, eventData, result); }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { DbCommandCounter.Increment(); return base.ReaderExecutingAsync(command, eventData, result, cancellationToken); }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    { DbCommandCounter.Increment(); return base.NonQueryExecuting(command, eventData, result); }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { DbCommandCounter.Increment(); return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken); }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    { DbCommandCounter.Increment(); return base.ScalarExecuting(command, eventData, result); }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    { DbCommandCounter.Increment(); return base.ScalarExecutingAsync(command, eventData, result, cancellationToken); }
}
