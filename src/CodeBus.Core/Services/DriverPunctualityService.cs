using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// مؤشر التزام السائق (أمر المالك ٢٥ ديسمبر): نسبة الرحلات التي انطلقت في موعدها (بهامش سماح)
/// من الرحلات التي انطلقت فعلًا، مع متوسط التأخير وعدد الرحلات الملغاة. الأساس: وقت الانطلاق الفعلي.
/// </summary>
public sealed class DriverPunctualityService
{
    public const int DefaultGraceMinutes = 15;

    public sealed record Row(string DriverName, int Trips, int Departed, int OnTime, int Late,
        decimal AvgDelayMinutes, int Cancelled, int Arrived = 0, int ArrivedLate = 0, decimal AvgArrivalDelayMinutes = 0m)
    {
        public int CommitmentPercent => Departed == 0 ? 0 : (int)Math.Round(OnTime * 100m / Departed);
    }

    private readonly CodeBusDbContext _db;

    public DriverPunctualityService(CodeBusDbContext db) => _db = db;

    public async Task<IReadOnlyList<Row>> BuildAsync(DateTime fromUtc, DateTime toUtc, int? officeId = null,
        int graceMinutes = DefaultGraceMinutes, CancellationToken ct = default)
    {
        var q = _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc && t.DriverId != null);
        if (officeId is int oid) q = q.Where(t => t.OfficeId == oid);
        var trips = await q.Select(t => new { t.DriverId, t.Status, t.DepartureAtUtc, t.DepartedAtUtc, t.ArrivalAtUtc, t.ArrivedAtUtc }).ToListAsync(ct);
        if (trips.Count == 0) return Array.Empty<Row>();

        var driverIds = trips.Select(t => t.DriverId!.Value).Distinct().ToList();
        var names = await _db.Drivers.AsNoTracking().Where(d => driverIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.FullName, ct);

        return trips.GroupBy(t => t.DriverId!.Value)
            .Select(g =>
            {
                var departed = g.Where(t => t.DepartedAtUtc is not null).ToList();
                var onTime = departed.Count(t => (t.DepartedAtUtc!.Value - t.DepartureAtUtc).TotalMinutes <= graceMinutes);
                var late = departed.Count - onTime;
                var avgDelay = departed.Count == 0
                    ? 0m
                    : decimal.Round((decimal)departed.Average(t => (t.DepartedAtUtc!.Value - t.DepartureAtUtc).TotalMinutes), 1);
                // أمر main ٢٨ ديسمبر: التأخير يشمل الوصول الفعلي أيضًا، لا الإقلاع وحده.
                var arrived = g.Where(t => t.ArrivedAtUtc is not null).ToList();
                var arrivedLate = arrived.Count(t => (t.ArrivedAtUtc!.Value - t.ArrivalAtUtc).TotalMinutes > graceMinutes);
                var avgArrival = arrived.Count == 0
                    ? 0m
                    : decimal.Round((decimal)arrived.Average(t => (t.ArrivedAtUtc!.Value - t.ArrivalAtUtc).TotalMinutes), 1);
                return new Row(names.GetValueOrDefault(g.Key, "سائق"), g.Count(), departed.Count, onTime, late,
                    avgDelay, g.Count(t => t.Status == TripStatus.Cancelled), arrived.Count, arrivedLate, avgArrival);
            })
            .OrderByDescending(r => r.CommitmentPercent).ThenBy(r => r.AvgDelayMinutes)
            .ToList();
    }
}
