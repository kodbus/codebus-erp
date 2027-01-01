using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// مجموع التحكم اليومي لكل مكتب (قرار المالك ٣١ ديسمبر): يُحسب من حركات اليوم نفسها — لا يُكتب بيد أحد —
/// ويُقارن بمجموع الخزنة والوردية والقيود، ويظهر بشارة «مطابق» أو «فرق» مع الرقم.
/// </summary>
public sealed class DailyControlService
{
    private readonly CodeBusDbContext _db;

    public DailyControlService(CodeBusDbContext db) => _db = db;

    public sealed record Row(
        int OfficeId, string OfficeName,
        decimal TicketsRevenue, int TicketsCount,
        decimal CashIn, decimal CashOut,
        decimal ShiftHandedOver, int ShiftCount,
        decimal JournalDebit, decimal JournalCredit)
    {
        /// <summary>مجموع حركة الخزنة الصافي لهذا اليوم.</summary>
        public decimal TreasuryNet => decimal.Round(CashIn - CashOut, 2);

        /// <summary>الفرق بين الخزنة والوردية (موجب = الخزنة أكبر).</summary>
        public decimal DiffShift => decimal.Round(TreasuryNet - ShiftHandedOver, 2);

        /// <summary>الفرق بين الخزنة والقيود المدينة (موجب = الخزنة أكبر من القيد).</summary>
        public decimal DiffJournal => decimal.Round(TreasuryNet - decimal.Round(JournalDebit - JournalCredit, 2), 2);

        public bool ShiftMatches => Math.Abs(DiffShift) < 0.01m;
        public bool JournalMatches => Math.Abs(DiffJournal) < 0.01m;
        public bool AllMatch => ShiftMatches && JournalMatches;
    }

    /// <summary>الصفوف لمكتب واحد أو لكل المكاتب في يوم واحد (بتوقيت القاهرة).</summary>
    public async Task<IReadOnlyList<Row>> BuildAsync(DateTime cairoDate, int? officeId = null, CancellationToken ct = default)
    {
        var fromUtc = Fmt.FromCairo(cairoDate.Date);
        var toUtc = Fmt.FromCairo(cairoDate.Date.AddDays(1));
        var day = cairoDate.ToString("yyyy-MM-dd");

        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking()
            .Where(o => officeId == null || o.Id == officeId).ToListAsync(ct))
            .Select(o => new { o.Id, o.Name }).ToList();

        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= fromUtc && t.IssuedAtUtc < toUtc)
            .Select(t => new { t.OfficeId, t.PaidAmount }).ToListAsync(ct);

        var cash = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.OccurredAtUtc >= fromUtc && t.OccurredAtUtc < toUtc)
            .Select(t => new { t.OfficeId, t.Direction, t.Amount }).ToListAsync(ct);

        // الوردية: المبلغ المعلن (DeclaredCash) في الورديات المقفلة في هذا اليوم — جدول Shifts بلا كيان،
        // فيُقرأ بـSQL مباشر كما يفعل ShiftService (الجدول قد لا يكون موجودًا بعد، فلا تُسقط الصفحة).
        var shifts = new List<(int OfficeId, decimal Cash)>();
        try
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = Data.SqlDialect.Apply(
                "SELECT OfficeId, DeclaredCash FROM Shifts WHERE IsOpen = 0 AND ClosedAtUtc >= @f AND ClosedAtUtc < @t",
                _db.Database.IsSqlServer());
            var pf = cmd.CreateParameter(); pf.ParameterName = "@f"; pf.Value = fromUtc; cmd.Parameters.Add(pf);
            var pt = cmd.CreateParameter(); pt.ParameterName = "@t"; pt.Value = toUtc; cmd.Parameters.Add(pt);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var oid = Convert.ToInt32(r.GetValue(0));
                var cashText = r.IsDBNull(1) ? "0" : Convert.ToString(r.GetValue(1)) ?? "0";
                shifts.Add((oid, decimal.TryParse(cashText, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m));
            }
        }
        catch { /* لا ورديات بعد */ }

        // القيود: سطور القيود التي تاريخها هذا اليوم.
        var lines = await (from l in _db.JournalLines.AsNoTracking()
                           join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.Id
                           where e.EntryDate == day
                           select new { e.OfficeId, l.Debit, l.Credit }).ToListAsync(ct);

        var rows = new List<Row>();
        foreach (var o in offices)
        {
            var tk = tickets.Where(t => t.OfficeId == o.Id).ToList();
            var cs = cash.Where(c => c.OfficeId == o.Id).ToList();
            var sh = shifts.Where(s => s.OfficeId == o.Id).ToList();
            var jl = lines.Where(l => l.OfficeId == null || l.OfficeId == o.Id).ToList();
            rows.Add(new Row(o.Id, o.Name,
                decimal.Round(tk.Sum(t => t.PaidAmount), 2), tk.Count,
                decimal.Round(cs.Where(c => c.Direction == LedgerDirection.In).Sum(c => c.Amount), 2),
                decimal.Round(cs.Where(c => c.Direction == LedgerDirection.Out).Sum(c => c.Amount), 2),
                decimal.Round(sh.Sum(s => s.Cash), 2), sh.Count,
                decimal.Round(jl.Sum(l => l.Debit), 2),
                decimal.Round(jl.Sum(l => l.Credit), 2)));
        }
        return rows;
    }
}
