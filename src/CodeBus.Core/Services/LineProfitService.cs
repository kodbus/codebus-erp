using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// ترتيب الخطوط بالأرباح (أمر المالك ٢٥ ديسمبر): لكل خط — إيراد التذاكر المحصَّل، ومصروفات الرحلات المسجّلة
/// على نفس الخط من الخزينة، وصافي الربح، ثم ترتيب الخطوط من الأعلى ربحًا للأقل.
/// لا تُخترع بيانات: ما لا يوجد مصروف مسجّل يظهر صفرًا.
/// </summary>
public sealed class LineProfitService
{
    public sealed record Row(string LineName, int Trips, int Tickets, decimal Revenue, decimal Expenses, decimal Profit,
        int Seats = 0)
    {
        public decimal MarginPercent => Revenue <= 0 ? 0m : decimal.Round(Profit * 100m / Revenue, 1);
        /// <summary>السعر المقترح للخط (البند ٢٨): متوسط ما دُفع فعلًا للتذكرة. لا يُكتب تلقائيًا في أي رحلة.</summary>
        public decimal SuggestedPrice => Tickets <= 0 ? 0m : decimal.Round(Revenue / Tickets, 2);

        /// <summary>نسبة إشغال الخط: المباع من المقاعد المعروضة (البند ٢٧ من ورقة المالك).</summary>
        public decimal OccupancyPercent => Seats <= 0 ? 0m : decimal.Round(Tickets * 100m / Seats, 1);
    }

    private readonly CodeBusDbContext _db;

    public LineProfitService(CodeBusDbContext db) => _db = db;

    public async Task<IReadOnlyList<Row>> BuildAsync(DateTime fromUtc, DateTime toUtc, int? officeId = null,
        CancellationToken ct = default)
    {
        var tripQuery = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc);
        if (officeId is int oid) tripQuery = tripQuery.Where(t => t.OfficeId == oid);
        var trips = await tripQuery.Select(t => new { t.Id, t.LineName, t.OfficeId, t.SeatCapacity }).ToListAsync(ct);
        if (trips.Count == 0) return Array.Empty<Row>();

        var tripIds = trips.Select(t => t.Id).ToList();
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => tripIds.Contains(t.TripId) && t.Status == TicketStatus.Issued)
            .Select(t => new { t.TripId, t.PaidAmount }).ToListAsync(ct);

        var expenses = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.TripId != null && tripIds.Contains(t.TripId!.Value) && t.Direction == LedgerDirection.Out)
            .Select(t => new { t.TripId, t.Amount }).ToListAsync(ct);

        var byLine = trips.GroupBy(t => string.IsNullOrWhiteSpace(t.LineName) ? "بلا خط" : t.LineName);
        var rows = new List<Row>();
        foreach (var g in byLine)
        {
            var ids = g.Select(x => x.Id).ToHashSet();
            var revenue = decimal.Round(tickets.Where(t => ids.Contains(t.TripId)).Sum(t => t.PaidAmount), 2);
            var spent = decimal.Round(expenses.Where(e => e.TripId is int id && ids.Contains(id)).Sum(e => e.Amount), 2);
            var seats = g.Sum(x => x.SeatCapacity);
            rows.Add(new Row(g.Key, g.Count(), tickets.Count(t => ids.Contains(t.TripId)), revenue, spent,
                decimal.Round(revenue - spent, 2), seats));
        }
        return rows.OrderByDescending(r => r.Profit).ThenByDescending(r => r.Revenue).ToList();
    }

    /// <summary>صف إيراد خط بحسب الوكيل (البند ٣٤): كم تذكرة وكم حصّل كل وكيل على كل خط.</summary>
    public sealed record AgentRow(string LineName, string AgentName, int Tickets, decimal Revenue);

    /// <summary>
    /// إيراد كل خط بحسب الوكيل (البند ٣٤ — طلب المالك ٣٠ ديسمبر): نفس نطاق الفترة والمكتب، والتذاكر السارية فقط،
    /// والمحصَّل هو المدفوع فعلًا لا سعر التذكرة. التذكرة بلا وكيل تُنسب إلى «بيع مباشر».
    /// </summary>
    public async Task<IReadOnlyList<AgentRow>> BuildByAgentAsync(DateTime fromUtc, DateTime toUtc, int? officeId = null,
        CancellationToken ct = default)
    {
        var tripQuery = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc);
        if (officeId is int oid) tripQuery = tripQuery.Where(t => t.OfficeId == oid);
        var trips = await tripQuery.Select(t => new { t.Id, t.LineName }).ToListAsync(ct);
        if (trips.Count == 0) return Array.Empty<AgentRow>();

        var tripIds = trips.Select(t => t.Id).ToList();
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => tripIds.Contains(t.TripId) && t.Status == TicketStatus.Issued)
            .Select(t => new { t.TripId, t.AgentId, t.PaidAmount }).ToListAsync(ct);
        if (tickets.Count == 0) return Array.Empty<AgentRow>();

        var agentIds = tickets.Where(t => t.AgentId is > 0).Select(t => t.AgentId!.Value).Distinct().ToList();
        var names = await _db.BookingAgents.AsNoTracking().Where(a => agentIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Name }).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var lineOf = trips.ToDictionary(t => t.Id, t => string.IsNullOrWhiteSpace(t.LineName) ? "بلا خط" : t.LineName);

        return tickets
            .GroupBy(t => new
            {
                Line = lineOf[t.TripId],
                Agent = t.AgentId is int id && names.ContainsKey(id) ? names[id]
                    : t.AgentId is int missing ? "وكيل رقم " + missing
                    : "بيع مباشر (بلا وكيل)"
            })
            .Select(g => new AgentRow(g.Key.Line, g.Key.Agent, g.Count(), decimal.Round(g.Sum(x => x.PaidAmount), 2)))
            .OrderBy(r => r.LineName).ThenByDescending(r => r.Revenue).ToList();
    }
}
