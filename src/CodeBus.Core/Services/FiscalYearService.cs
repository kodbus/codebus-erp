using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// السنة المالية والإغلاق (طلب المالك ٢٤ ديسمبر): نتيجة العام تُقرأ من القيود المرحّلة،
/// ثم تُقفل بقيد إغلاق واحد ينقل أرصدة الإيرادات والمصروفات إلى «أرباح مرحّلة» 3020،
/// ويُقفل الدفتر حتى ٣١ ديسمبر من ذلك العام. لا يُعدَّل قيد ولا يُحذف.
/// </summary>
public sealed class FiscalYearService
{
    public const string RetainedEarnings = "3020";
    public const string SourceType = "yearend";

    private readonly CodeBusDbContext _db;
    private readonly AccountingService _accounting;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public FiscalYearService(CodeBusDbContext db, AccountingService accounting, AuditService audit, IAppClock clock)
    {
        _db = db; _accounting = accounting; _audit = audit; _clock = clock;
    }

    public sealed record AccountResult(string Code, string Name, decimal Debit, decimal Credit, decimal Balance);
    public sealed record FiscalYearResult(
        string Year,
        string FromDate,
        string ToDate,
        IReadOnlyList<AccountResult> Revenue,
        IReadOnlyList<AccountResult> Expenses,
        decimal TotalRevenue,
        decimal TotalExpenses,
        decimal Net,
        bool Closed,
        string? ClosedReference,
        int Entries);

    private static (string From, string To) Range(string year)
        => (year + "-01-01", (int.Parse(year) + 1).ToString("0000") + "-01-01");

    /// <summary>معاينة نتيجة العام من القيود المرحّلة (بلا أي كتابة).</summary>
    public async Task<FiscalYearResult> PreviewAsync(string year, CancellationToken ct = default)
    {
        var (from, to) = Range(year);
        var entries = await _db.JournalEntries.AsNoTracking()
            .Select(e => new { e.Id, e.EntryDate, e.SourceType, e.SourceId, e.Reference })
            .ToListAsync(ct);
        var period = entries.Where(e => string.CompareOrdinal(e.EntryDate ?? "", from) >= 0
                                     && string.CompareOrdinal(e.EntryDate ?? "", to) < 0).ToList();
        var closedEntry = entries.FirstOrDefault(e => e.SourceType == SourceType && e.SourceId == year);

        var ids = period.Select(e => e.Id).ToList();
        var lines = ids.Count == 0
            ? new List<JournalLine>()
            : await _db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.JournalEntryId)).ToListAsync(ct);

        var rev = lines.Where(l => FinancialStatementsService.ClassOf(l.AccountCode) == "rev")
            .GroupBy(l => l.AccountCode)
            .Select(g => new AccountResult(g.Key, AccountingService.AccountName(g.Key), g.Sum(x => x.Debit), g.Sum(x => x.Credit), g.Sum(x => x.Credit - x.Debit)))
            .Where(r => Math.Abs(r.Balance) > 0.004m)
            .OrderByDescending(r => r.Balance).ToList();
        var exp = lines.Where(l => FinancialStatementsService.ClassOf(l.AccountCode) == "exp")
            .GroupBy(l => l.AccountCode)
            .Select(g => new AccountResult(g.Key, AccountingService.AccountName(g.Key), g.Sum(x => x.Debit), g.Sum(x => x.Credit), g.Sum(x => x.Debit - x.Credit)))
            .Where(r => Math.Abs(r.Balance) > 0.004m)
            .OrderByDescending(r => r.Balance).ToList();

        var totalRev = decimal.Round(rev.Sum(r => r.Balance), 2);
        var totalExp = decimal.Round(exp.Sum(r => r.Balance), 2);
        return new FiscalYearResult(year, from, to, rev, exp, totalRev, totalExp,
            decimal.Round(totalRev - totalExp, 2),
            closedEntry is not null, closedEntry?.Reference, period.Count);
    }

    /// <summary>إغلاق السنة: قيد واحد يصفّر الإيرادات والمصروفات وينقل الصافي إلى 3020، ثم قفل الدفتر حتى ٣١ ديسمبر.</summary>
    public async Task<OperationResult<JournalEntry>> CloseAsync(Actor actor, string year, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<JournalEntry>.Fail("إغلاق السنة المالية من صلاحية المالك فقط.", "forbidden");
        if (year.Length != 4 || !int.TryParse(year, out var y) || y < 2000 || y > 2100)
            return OperationResult<JournalEntry>.Fail("سنة غير صحيحة.", "invalid_year");

        await _accounting.EnsureTablesAsync(ct);
        var preview = await PreviewAsync(year, ct);
        if (preview.Closed)
            return OperationResult<JournalEntry>.Fail($"سنة {year} مغلقة بالفعل بقيد {preview.ClosedReference}.", "already_closed");
        if (preview.Entries == 0)
            return OperationResult<JournalEntry>.Fail($"لا قيود مرحّلة في سنة {year}.", "no_entries");
        if (Math.Abs(preview.TotalRevenue) < 0.005m && Math.Abs(preview.TotalExpenses) < 0.005m)
            return OperationResult<JournalEntry>.Fail($"لا إيرادات ولا مصروفات في سنة {year} تلزم إغلاقها.", "nothing_to_close");

        var entry = new JournalEntry
        {
            EntryDate = year + "-12-31",
            CreatedAtUtc = _clock.UtcNow,
            Memo = $"إغلاق السنة المالية {year} — ترحيل النتيجة إلى الأرباح المرحّلة",
            SourceType = SourceType,
            SourceId = year,
            CreatedBy = actor.UserName,
            Reference = $"JE-YE-{year}"
        };
        // الإيرادات مدينة بأرصدتها (دائن) والمصروفات دائنة بأرصدتها (مدين)، والفرق إلى 3020.
        foreach (var r in preview.Revenue)
            entry.Lines.Add(new JournalLine { AccountCode = r.Code, Debit = r.Balance, Credit = 0m, Memo = "إغلاق إيراد" });
        foreach (var e in preview.Expenses)
            entry.Lines.Add(new JournalLine { AccountCode = e.Code, Debit = 0m, Credit = e.Balance, Memo = "إغلاق مصروف" });
        if (preview.Net >= 0)
            entry.Lines.Add(new JournalLine { AccountCode = RetainedEarnings, Debit = 0m, Credit = preview.Net, Memo = "صافي ربح العام" });
        else
            entry.Lines.Add(new JournalLine { AccountCode = RetainedEarnings, Debit = -preview.Net, Credit = 0m, Memo = "صافي خسارة العام" });

        var dr = entry.Lines.Sum(l => l.Debit);
        var cr = entry.Lines.Sum(l => l.Credit);
        if (Math.Abs(dr - cr) > 0.005m)
            return OperationResult<JournalEntry>.Fail("قيد الإغلاق غير متوازن؛ لم يُحفظ شيء.", "unbalanced");

        _db.JournalEntries.Add(entry);
        await _db.SaveChangesAsync(ct);

        var lockResult = await _accounting.SetLockAsync(actor, year + "-12-31", ct);
        if (!lockResult.Succeeded)
            return OperationResult<JournalEntry>.Fail("حُفظ قيد الإغلاق لكن قفل الفترة لم يُطبَّق: " + lockResult.Error, "lock_failed");

        _audit.Log(actor, "إغلاق سنة مالية", "Journal", entry.Id.ToString(),
            $"سنة {year}: إيرادات {Fmt.Money(preview.TotalRevenue)} − مصروفات {Fmt.Money(preview.TotalExpenses)} = {Fmt.Money(preview.Net)} إلى حساب {RetainedEarnings}. قُفل الدفتر حتى {year}-12-31.");
        await _db.SaveChangesAsync(ct);
        return OperationResult<JournalEntry>.Ok(entry);
    }
}
