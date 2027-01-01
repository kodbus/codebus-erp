using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الموازنات التقديرية (البند ١١): تُدخل من الشاشة، وتُقارَن بالمصروف الفعلي.
/// لا أرقام مبدئية من عندنا — تبدأ فارغة تمامًا.
/// </summary>
public sealed class BudgetService
{
    public sealed record Line(string Month, string AccountCode, string AccountName, decimal Planned, decimal Actual)
    {
        public decimal Variance => decimal.Round(Planned - Actual, 2);
        public int UsedPercent => Planned <= 0 ? 0 : (int)Math.Round(Actual * 100m / Planned);
    }

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public BudgetService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public async Task<OperationResult<int>> SetAsync(Actor actor, string month, string accountCode, decimal planned, string? note, CancellationToken ct = default)
    {
        if (month.Length != 7) return OperationResult<int>.Fail("صيغة الشهر يجب أن تكون yyyy-MM.", "invalid_month");
        if (string.IsNullOrWhiteSpace(accountCode)) return OperationResult<int>.Fail("اختر الحساب.", "invalid_account");
        if (planned < 0) return OperationResult<int>.Fail("المبلغ المخطط لا يكون سالبًا.", "invalid_amount");

        var row = await _db.Set<Budget>().FirstOrDefaultAsync(b => b.Month == month && b.AccountCode == accountCode, ct);
        if (row is null)
        {
            row = new Budget { Month = month, AccountCode = accountCode, PlannedAmount = decimal.Round(planned, 2), Note = note, CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.Add(row);
        }
        else
        {
            row.PlannedAmount = decimal.Round(planned, 2);
            row.Note = note;
        }
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(row.Id);
    }

    /// <summary>مقارنة الموازنة بالمصروف الفعلي لشهر: كل صف = حساب مخطط + ما صُرف فعليًا.</summary>
    public async Task<IReadOnlyList<Line>> CompareAsync(string month, CancellationToken ct = default)
    {
        var budgets = await _db.Set<Budget>().AsNoTracking().Where(b => b.Month == month).ToListAsync(ct);
        if (budgets.Count == 0) return Array.Empty<Line>();

        var entries = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.EntryDate.StartsWith(month))
            .Select(e => e.Id).ToListAsync(ct);
        var lines = entries.Count == 0
            ? new List<JournalLine>()
            : await _db.JournalLines.AsNoTracking().Where(l => entries.Contains(l.JournalEntryId)).ToListAsync(ct);

        return budgets
            .OrderBy(b => b.AccountCode, StringComparer.Ordinal)
            .Select(b =>
            {
                var actual = lines.Where(l => l.AccountCode == b.AccountCode).Sum(l => l.Debit - l.Credit);
                return new Line(b.Month, b.AccountCode, AccountingService.AccountLabel(b.AccountCode), b.PlannedAmount, decimal.Round(actual, 2));
            })
            .ToList();
    }

    public Task<List<Budget>> ListAsync(string? month = null, CancellationToken ct = default)
        => _db.Set<Budget>().AsNoTracking()
            .Where(b => month == null || b.Month == month)
            .OrderByDescending(b => b.Month).ThenBy(b => b.AccountCode)
            .ToListAsync(ct);
}
