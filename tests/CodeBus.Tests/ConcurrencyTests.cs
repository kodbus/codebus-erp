using System.Diagnostics;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Security;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قياس تحمّل ملف SQLite الواحد (أمر main ٢٥ ديسمبر): بيع متزامن حقيقي على قاعدة ملف واحدة،
/// بنفس مسار البيع في التطبيق. النتيجة تُكتب في /tmp/concurrency.txt بالأرقام لا بالوصف.
/// </summary>
public class ConcurrencyTests
{
    private static async Task<(TestDb Fx, SeedIds Seed)> PrepareAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 18, 0, 0, DateTimeKind.Utc));
        using var db = await fx.CreateAsync();
        var seed = await Fixtures.SeedAsync(db, fx, capacity: 200);
        await db.SaveChangesAsync();
        return (fx, seed);
    }

    private static async Task<(int ok, int fail, long maxMs, long totalMs, List<string> errors)> RunAsync(TestDb fx, SeedIds seed, int parallel)
    {
        var sw = Stopwatch.StartNew();
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        var latencies = new System.Collections.Concurrent.ConcurrentBag<long>();
        var ok = 0;
        var fail = 0;
        await Parallel.ForAsync(0, parallel, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (i, ct) =>
        {
            var one = Stopwatch.StartNew();
            try
            {
                await using var db = fx.NewContext();
                var audit = new AuditService(db, fx.Clock);
                var booking = new BookingService(db, fx.Clock, audit);
                var actor = new Actor(seed.ClerkId, "clerk", Role.BookingClerk, "اختبار", seed.OfficeId);
                var res = await booking.BookSeatAsync(new BookSeatRequest
                {
                    TripId = seed.TripId, SeatNumber = i + 1, PassengerName = $"راكب {i}", PaidAmount = 100m, PayMethod = "cash"
                }, actor, ct);
                if (res.Succeeded) Interlocked.Increment(ref ok);
                else { Interlocked.Increment(ref fail); errors.Add(res.Code + ": " + res.Error); }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref fail);
                errors.Add(ex.GetBaseException().GetType().Name + ": " + ex.GetBaseException().Message);
            }
            latencies.Add(one.ElapsedMilliseconds);
        });
        sw.Stop();
        var max = latencies.IsEmpty ? 0 : latencies.Max();
        return (ok, fail, max, sw.ElapsedMilliseconds, errors.Distinct().Take(5).ToList());
    }

    [Fact(DisplayName = "٢٠ ثم ٥٠ عملية بيع متزامنة على ملف SQLite واحد — تُقاس بالأرقام لا بالوصف")]
    public async Task Concurrent_Sales_On_One_Sqlite_File()
    {
        var lines = new List<string>();
        foreach (var parallel in new[] { 20, 50 })
        {
            var (fx, seed) = await PrepareAsync();
            await using var _fx = fx;
            var r = await RunAsync(fx, seed, parallel);
            lines.Add($"{parallel} متزامن: نجح {r.ok} · فشل {r.fail} · أطول {r.maxMs} مللي · الكل {r.totalMs} مللي" +
                      (r.errors.Count > 0 ? " · " + string.Join(" | ", r.errors) : ""));
            Assert.True(r.ok == parallel, $"{parallel} متزامن: نجح {r.ok} فشل {r.fail} — " + string.Join(" | ", r.errors));
            Assert.Equal(0, r.fail);
        }
        await File.WriteAllTextAsync("/tmp/concurrency.txt", string.Join("\n", lines) + "\n");
    }
}
