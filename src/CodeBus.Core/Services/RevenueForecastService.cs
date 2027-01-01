using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ١٤: توقع إيراد الشهر القادم.
/// الحساب شفّاف ومبني على بيانات مسجّلة فقط: متوسط إيراد آخر ثلاثة أشهر، ومتوسط الإيراد لكل رحلة،
/// وعدد رحلات الشهر القادم المجدولة. النتيجة مدى (متحفظ · متوسط · متفائل) لا رقمًا واحدًا،
/// لأنها تقدير لا وعد — والواجهة تكتب ذلك صريحًا.
/// </summary>
public class RevenueForecastService
{
    /// <summary>هامش التقدير حول المتوسط: ±١٥٪ (متحفظ/متفائل).</summary>
    public const decimal Spread = 0.15m;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public RevenueForecastService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public sealed record Forecast(
        string NextMonthLabel,
        int NextMonthTrips,
        decimal Low,
        decimal Mid,
        decimal High,
        decimal AvgMonthlyRevenue,
        decimal AvgPerTripRevenue,
        int MonthsUsed,
        string Basis);

    /// <summary>الحساب نفسه — دالة نقية قابلة للاختبار.</summary>
    public static Forecast Calculate(string nextMonthLabel, decimal avgMonthlyRevenue, decimal avgPerTripRevenue,
        int nextMonthTrips, int monthsUsed)
    {
        var mid = nextMonthTrips > 0
            ? decimal.Round(avgPerTripRevenue * nextMonthTrips, 2)
            : decimal.Round(avgMonthlyRevenue, 2);
        var low = decimal.Round(mid * (1 - Spread), 2);
        var high = decimal.Round(mid * (1 + Spread), 2);
        if (mid < 0) { low = mid = high = 0; }

        var basis = nextMonthTrips > 0
            ? $"متوسط إيراد الرحلة {Fmt.Money(avgPerTripRevenue)} ج × {nextMonthTrips} رحلة مجدولة للشهر القادم"
            : $"لا رحلات مجدولة للشهر القادم بعد، فالتقدير على متوسط آخر {monthsUsed} شهر ({Fmt.Money(avgMonthlyRevenue)} ج)";
        return new Forecast(nextMonthLabel, nextMonthTrips, low, mid, high,
            decimal.Round(avgMonthlyRevenue, 2), decimal.Round(avgPerTripRevenue, 2), monthsUsed, basis);
    }

    /// <summary>يبني التوقع من قاعدة البيانات: آخر ثلاثة أشهر مكتملة + رحلات الشهر القادم.</summary>
    public async Task<Forecast> BuildAsync(CancellationToken ct = default)
    {
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var thisMonthStart = new DateTime(today.Year, today.Month, 1);
        var nextMonthStart = thisMonthStart.AddMonths(1);
        var nextMonthLabel = nextMonthStart.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

        decimal totalRevenue = 0;
        var totalTrips = 0;
        var monthsUsed = 0;
        for (var i = 1; i <= 3; i++)
        {
            var from = thisMonthStart.AddMonths(-i);
            var to = from.AddMonths(1);
            var fromUtc = Fmt.FromCairo(from);
            var toUtc = Fmt.FromCairo(to);

            var trips = await _db.Trips.AsNoTracking()
                .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc && t.Status != TripStatus.Cancelled)
                .Select(t => new { t.Id, t.TicketPrice })
                .ToListAsync(ct);
            if (trips.Count == 0) continue;
            monthsUsed++;
            var ids = trips.Select(t => t.Id).ToList();
            var sold = await _db.Tickets.AsNoTracking()
                .Where(x => ids.Contains(x.TripId) && x.Status != TicketStatus.Cancelled)
                .GroupBy(x => x.TripId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
            var soldMap = sold.ToDictionary(x => x.Key, x => x.N);
            totalRevenue += trips.Sum(t => (soldMap.TryGetValue(t.Id, out var n) ? n : 0) * t.TicketPrice);
            totalTrips += trips.Count;
        }

        var avgMonthly = monthsUsed > 0 ? totalRevenue / monthsUsed : 0m;
        var avgPerTrip = totalTrips > 0 ? totalRevenue / totalTrips : 0m;

        var nextFromUtc = Fmt.FromCairo(nextMonthStart);
        var nextToUtc = Fmt.FromCairo(nextMonthStart.AddMonths(1));
        var nextTrips = await _db.Trips.AsNoTracking()
            .CountAsync(t => t.DepartureAtUtc >= nextFromUtc && t.DepartureAtUtc < nextToUtc && t.Status != TripStatus.Cancelled, ct);

        return Calculate(nextMonthLabel, avgMonthly, avgPerTrip, nextTrips, Math.Max(monthsUsed, 1));
    }
}
