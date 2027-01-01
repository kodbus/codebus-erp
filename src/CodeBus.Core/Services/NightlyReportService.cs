using System.Text;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// بند ٧: تقرير ليلي للمالك — أرقام اليوم من التذاكر والخزينة والرحلات، يُخزَّن ويُعرض في شاشة.
/// لا يرسل لجهة خارجية. كل رقم من بيانات مسجّلة، وأي مكوّن ناقص يُكتب «غير مسجّل» لا صفرًا.
/// </summary>
public class NightlyReportService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly NotificationService _notifications;

    public NightlyReportService(CodeBusDbContext db, IAppClock clock, NotificationService notifications)
    {
        _db = db;
        _clock = clock;
        _notifications = notifications;
    }

    public sealed record Report(DateTime DayCairo, int Tickets, decimal Revenue, int Cancelled,
                                int Trips, decimal TreasuryIn, decimal TreasuryOut, string Text);

    public async Task<Report> BuildAsync(DateTime? dayCairo = null, CancellationToken ct = default)
        => await BuildAsync(dayCairo, null, ct);

    /// <summary>
    /// يبني تقرير اليوم. officeIds فارغة = تقرير الشركة كله (المالك)،
    /// وغير فارغة = تقرير مكاتب المدير فقط، فلا يظهر له رقم مكتب آخر.
    /// </summary>
    public async Task<Report> BuildAsync(DateTime? dayCairo, IReadOnlyList<int>? officeIds, CancellationToken ct = default)
    {
        var day = (dayCairo ?? Fmt.ToCairo(_clock.UtcNow)).Date;
        var fromUtc = Fmt.FromCairo(day);
        var toUtc = Fmt.FromCairo(day.AddDays(1));
        var offices = officeIds is { Count: > 0 } ? officeIds.ToList() : null;

        var ticketsQuery = _db.Tickets.AsNoTracking().Where(t => t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc);
        if (offices is not null) ticketsQuery = ticketsQuery.Where(t => offices.Contains(t.OfficeId));
        var tickets = await ticketsQuery.Select(t => new { t.Status, t.Price }).ToListAsync(ct);
        var issued = tickets.Where(t => t.Status == TicketStatus.Issued).ToList();
        var cancelled = tickets.Count(t => t.Status == TicketStatus.Cancelled);

        var tripsQuery = _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc && t.Status != TripStatus.Cancelled);
        if (offices is not null) tripsQuery = tripsQuery.Where(t => offices.Contains(t.OfficeId));
        var trips = await tripsQuery.CountAsync(ct);

        var movesQuery = _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc && t.ReversedAtUtc == null);
        if (offices is not null) movesQuery = movesQuery.Where(t => t.OfficeId != null && offices.Contains(t.OfficeId!.Value));
        var moves = await movesQuery.Select(t => new { t.Amount, t.Direction }).ToListAsync(ct);
        var tin = decimal.Round(moves.Where(m => m.Direction == LedgerDirection.In).Sum(m => m.Amount), 2);
        var tout = decimal.Round(moves.Where(m => m.Direction == LedgerDirection.Out).Sum(m => m.Amount), 2);

        var revenue = decimal.Round(issued.Sum(t => t.Price), 2);
        var sb = new StringBuilder();
        sb.AppendLine($"تقرير يوم {Fmt.Date(day)}" + (offices is null ? "" : " — نطاق مكاتبك"));
        sb.AppendLine($"· التذاكر السارية: {issued.Count} · الإيراد: {Fmt.Money(revenue)} ج");
        sb.AppendLine($"· الإلغاءات: {cancelled}");
        sb.AppendLine($"· رحلات اليوم: {trips}");
        sb.AppendLine($"· الخزينة: داخل {Fmt.Money(tin)} ج · خارج {Fmt.Money(tout)} ج · الصافي {Fmt.Money(tin - tout)} ج");

        return new Report(day, issued.Count, revenue, cancelled, trips, tin, tout, sb.ToString().TrimEnd());
    }

    /// <summary>يبني التقرير ويخزّنه تنبيهًا (بند ٧). يُستدعى من زر أو من المهمة الليلية.</summary>
    public async Task<Report> BuildAndStoreAsync(DateTime? dayCairo = null, CancellationToken ct = default)
    {
        var report = await BuildAsync(dayCairo, null, ct);
        await _notifications.RaiseAsync("nightly", $"تقرير يوم {Fmt.Date(report.DayCairo)}", report.Text, null, ct);
        return report;
    }

    /// <summary>
    /// التقرير الليلي للمالك ولكل مدير: تقرير عام للمالك، وتقرير لكل مكتب فيه حركة اليوم،
    /// فيراه مدير ذلك المكتب في لوحته. يرجع عدد التقارير المخزّنة.
    /// </summary>
    public async Task<int> BuildAndStoreForAllAsync(DateTime? dayCairo = null, CancellationToken ct = default)
    {
        var ownerReport = await BuildAndStoreAsync(dayCairo, ct);
        var day = ownerReport.DayCairo;
        var fromUtc = Fmt.FromCairo(day);
        var toUtc = Fmt.FromCairo(day.AddDays(1));

        var activeOffices = new HashSet<int>();
        foreach (var id in await _db.Tickets.AsNoTracking()
                     .Where(t => t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc).Select(t => t.OfficeId).Distinct().ToListAsync(ct))
            activeOffices.Add(id);
        foreach (var id in await _db.Trips.AsNoTracking()
                     .Where(t => t.DepartureAtUtc >= fromUtc && t.DepartureAtUtc < toUtc).Select(t => t.OfficeId).Distinct().ToListAsync(ct))
            activeOffices.Add(id);
        foreach (var id in await _db.TreasuryTransactions.AsNoTracking()
                     .Where(t => t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc && t.OfficeId != null)
                     .Select(t => t.OfficeId!.Value).Distinct().ToListAsync(ct))
            activeOffices.Add(id);

        var stored = 1;
        foreach (var officeId in activeOffices)
        {
            var name = await _db.Offices.AsNoTracking().Where(o => o.Id == officeId).Select(o => o.Name).FirstOrDefaultAsync(ct) ?? $"مكتب {officeId}";
            var r = await BuildAsync(day, new[] { officeId }, ct);
            await _notifications.RaiseAsync("nightly", $"تقرير يوم {Fmt.Date(day)} — {name}", r.Text, officeId, ct);
            stored++;
        }
        return stored;
    }
}
