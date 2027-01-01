using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// بند ١٠: لوحة مقارنة المكاتب أسبوعيًا — كل مكتب: تذاكر سارية، إيراد، إلغاءات، ومقارنة بالأسبوع السابق.
/// قراءة فقط، وكل الأرقام من التذاكر المسجّلة (لا تقدير).
/// </summary>
public class OfficeComparisonService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public OfficeComparisonService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public sealed record Row(int OfficeId, string OfficeName, int Tickets, decimal Revenue, int Cancelled,
                             int PrevTickets, decimal PrevRevenue, int PrevCancelled)
    {
        public int TicketDelta => Tickets - PrevTickets;
        public decimal RevenueDelta => decimal.Round(Revenue - PrevRevenue, 2);
        public double RevenuePercent => PrevRevenue == 0m ? (Revenue == 0m ? 0 : 100) : (double)decimal.Round((Revenue - PrevRevenue) / PrevRevenue * 100m, 1);
    }

    public sealed record Board(DateTime FromCairo, DateTime ToCairo, DateTime PrevFromCairo, DateTime PrevToCairo,
                               IReadOnlyList<Row> Rows)
    {
        public int TotalTickets => Rows.Sum(r => r.Tickets);
        public decimal TotalRevenue => Rows.Sum(r => r.Revenue);
        public int TotalCancelled => Rows.Sum(r => r.Cancelled);
    }

    /// <summary>لوحة الأسبوع: آخر ٧ أيام مقابل السبعة السابقة، بتوقيت القاهرة.</summary>
    public async Task<Board> BuildAsync(CancellationToken ct = default)
    {
        var todayCairo = Fmt.ToCairo(_clock.UtcNow).Date;
        var toCairo = todayCairo.AddDays(1);              // حصري
        var fromCairo = toCairo.AddDays(-7);
        var prevFromCairo = fromCairo.AddDays(-7);

        var fromUtc = Fmt.FromCairo(fromCairo);
        var toUtc = Fmt.FromCairo(toCairo);
        var prevFromUtc = Fmt.FromCairo(prevFromCairo);

        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct))
            .Select(o => new { o.Id, o.Name }).ToList();

        var current = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
            .Select(t => new { t.OfficeId, t.Status, t.Price }).ToListAsync(ct);

        var previous = await _db.Tickets.AsNoTracking()
            .Where(t => t.IssuedAtUtc >= prevFromUtc && t.IssuedAtUtc < fromUtc)
            .Select(t => new { t.OfficeId, t.Status, t.Price }).ToListAsync(ct);

        var rows = offices.Select(o =>
        {
            var cur = current.Where(t => t.OfficeId == o.Id).ToList();
            var prev = previous.Where(t => t.OfficeId == o.Id).ToList();
            return new Row(o.Id, o.Name,
                cur.Count(t => t.Status == TicketStatus.Issued),
                decimal.Round(cur.Where(t => t.Status == TicketStatus.Issued).Sum(t => t.Price), 2),
                cur.Count(t => t.Status == TicketStatus.Cancelled),
                prev.Count(t => t.Status == TicketStatus.Issued),
                decimal.Round(prev.Where(t => t.Status == TicketStatus.Issued).Sum(t => t.Price), 2),
                prev.Count(t => t.Status == TicketStatus.Cancelled));
        }).ToList();

        return new Board(fromCairo, toCairo.AddDays(-1), prevFromCairo, fromCairo.AddDays(-1), rows);
    }
}
