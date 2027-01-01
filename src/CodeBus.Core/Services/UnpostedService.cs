using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// «حركات بلا قيد» (قرار المالك ٢٥ ديسمبر): كل حركة خزينة بلا قيد محاسبي مقابل، بأرقامها وتاريخها ومصدرها.
/// **عرض فقط** — لا يُنشئ قيدًا ولا يصحّح شيئًا. الفرق يبقى ظاهرًا حتى يُعالَج بأمر صريح.
/// </summary>
public sealed class UnpostedService
{
    private readonly CodeBusDbContext _db;

    public UnpostedService(CodeBusDbContext db) { _db = db; }

    public sealed record Row(int Id, DateTime OccurredAtUtc, string Direction, string DirectionName, decimal Amount,
        string Category, string Description, int? OfficeId, string OfficeName, int? TicketId, string? TicketNumber,
        string? UserName, string? Reference, string Source);

    public sealed record Totals(int Count, decimal In, decimal Out, decimal Net);

    /// <summary>مصدر الحركة كما يُقرأ من الحقول نفسها لا من التخمين.</summary>
    private static string SourceOf(TreasuryTransaction m)
        => m.TicketId is int ? "تذكرة" : m.EmployeeId is int ? "موظف"
           : m.TripId is int ? "رحلة" : "حركة يدوية";

    public async Task<(IReadOnlyList<Row> Rows, Totals Totals)> ListAsync(int? officeId, CancellationToken ct = default)
    {
        var postedIds = (await _db.JournalEntries.AsNoTracking()
                .Where(e => e.SourceType == TreasuryPostingService.SourceType)
                .Select(e => e.SourceId)
                .ToListAsync(ct))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .ToHashSet();

        var query = _db.TreasuryTransactions.AsNoTracking().AsQueryable();
        if (officeId is int office) query = query.Where(m => m.OfficeId == office);

        var movements = await query.OrderByDescending(m => m.Id).Take(2000).ToListAsync(ct);
        var missing = movements.Where(m => !postedIds.Contains(m.Id.ToString())).ToList();

        var officeNames = await _db.Offices.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var ticketIds = missing.Where(m => m.TicketId is int).Select(m => m.TicketId!.Value).Distinct().ToList();
        var ticketNumbers = ticketIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Tickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.TicketNumber, ct);
        var userIds = missing.Where(m => m.UserId > 0).Select(m => m.UserId).Distinct().ToList();
        var userNames = userIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var rows = missing.Select(m => new Row(
            m.Id,
            m.OccurredAtUtc,
            m.Direction == LedgerDirection.In ? "in" : "out",
            m.Direction == LedgerDirection.In ? "داخل" : "خارج",
            decimal.Round(m.Amount, 2),
            m.Category ?? "",
            m.Description ?? "",
            m.OfficeId,
            m.OfficeId is int oid && officeNames.TryGetValue(oid, out var on) ? on : "—",
            m.TicketId,
            m.TicketId is int tid && ticketNumbers.TryGetValue(tid, out var tn) ? tn : null,
            m.UserId > 0 && userNames.TryGetValue(m.UserId, out var un) ? un : null,
            m.ReferenceNumber,
            SourceOf(m))).ToList();

        var totalIn = rows.Where(r => r.Direction == "in").Sum(r => r.Amount);
        var totalOut = rows.Where(r => r.Direction == "out").Sum(r => r.Amount);
        return (rows, new Totals(rows.Count, totalIn, totalOut, totalIn - totalOut));
    }
}
