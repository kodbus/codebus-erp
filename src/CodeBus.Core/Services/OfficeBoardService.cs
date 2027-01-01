using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// لوحة مقارنة المكاتب (أمر المالك ٢٦ ديسمبر — الفكرة ٥ من ست): لكل مكتب إيراد الفترة، ونسبة الإشغال،
/// والمتبقي على الركاب، مرتّبة، مع تصفية بالمجموعة والتاريخ. قراءة فقط من التذاكر والرحلات — لا تقدير.
/// </summary>
public sealed class OfficeBoardService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public OfficeBoardService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record Row(int OfficeId, string OfficeName, string? Group, int Tickets, decimal Revenue,
        int SoldSeats, int Capacity, decimal Due)
    {
        public double OccupancyPercent => Capacity <= 0 ? 0 : Math.Round(SoldSeats * 100.0 / Capacity, 1);
    }

    public sealed record Board(DateTime FromUtc, DateTime ToUtc, string? Group, IReadOnlyList<Row> Rows)
    {
        public decimal TotalRevenue => Rows.Sum(r => r.Revenue);
        public decimal TotalDue => Rows.Sum(r => r.Due);
        public int TotalTickets => Rows.Sum(r => r.Tickets);
        public int TotalSold => Rows.Sum(r => r.SoldSeats);
        public int TotalCapacity => Rows.Sum(r => r.Capacity);
        public double TotalOccupancy => TotalCapacity <= 0 ? 0 : Math.Round(TotalSold * 100.0 / TotalCapacity, 1);
    }

    /// <summary>لوحة الفترة: التاريخان بالتقويم المحلي (القاهرة)، والافتراضي اليوم.</summary>
    public async Task<Board> BuildAsync(string? fromDate, string? toDate, string? group, CancellationToken ct = default)
    {
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var from = Fmt.TryParseCairo(string.IsNullOrWhiteSpace(fromDate) ? today.ToString("yyyy-MM-dd") : fromDate!, "00:00", out var f) ? f : Fmt.FromCairo(today);
        var to = Fmt.TryParseCairo(string.IsNullOrWhiteSpace(toDate) ? today.ToString("yyyy-MM-dd") : toDate!, "23:59", out var t) ? t : Fmt.FromCairo(today.AddDays(1));
        if (to <= from) to = from.AddDays(1);

        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct));
        if (!string.IsNullOrWhiteSpace(group))
            offices = offices.Where(o => string.Equals(o.Group, group, StringComparison.OrdinalIgnoreCase)).ToList();

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= from && t.IssuedAtUtc < to && t.Status == TicketStatus.Issued)
            .Select(t => new { t.OfficeId, t.Price, t.Discount, t.PaidAmount, t.TripId })
            .ToListAsync(ct);
        var trips = await _db.Trips.AsNoTracking()
            .Where(tr => tr.DepartureAtUtc >= from && tr.DepartureAtUtc < to && tr.Status != TripStatus.Cancelled)
            .Select(tr => new { tr.Id, tr.OfficeId, tr.SeatCapacity })
            .ToListAsync(ct);
        var allocations = await _db.SeatAllocations.AsNoTracking()
            .Where(a => trips.Select(x => x.Id).Contains(a.TripId))
            .Select(a => a.TripId).ToListAsync(ct);

        var rows = offices.Select(o =>
        {
            var mine = tickets.Where(t => t.OfficeId == o.Id).ToList();
            var myTrips = trips.Where(t => t.OfficeId == o.Id).ToList();
            var tripIds = myTrips.Select(x => x.Id).ToHashSet();
            var sold = allocations.Count(id => tripIds.Contains(id));
            var capacity = myTrips.Sum(x => x.SeatCapacity);
            return new Row(o.Id, o.Name, o.Group, mine.Count,
                decimal.Round(mine.Sum(t => t.Price - t.Discount), 2), sold, capacity,
                decimal.Round(mine.Sum(t => Math.Max(0m, t.Price - t.Discount - t.PaidAmount)), 2));
        }).OrderByDescending(r => r.Revenue).ThenBy(r => r.OfficeName).ToList();

        return new Board(from, to, group, rows);
    }
}
