using CodeBus.Core.Domain;
using CodeBus.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// القوائم المالية (طلب المالك ٢٤ ديسمبر): تُقرأ من القيود المرحّلة فقط — لا من الخزينة ولا من التذاكر.
/// كل رقم هنا مجموع سطور دفتر اليومية، فما لم يُرحَّل قيد لا يظهر في أي قائمة.
/// </summary>
public sealed class FinancialStatementsService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public FinancialStatementsService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public sealed record StatementLine(string Code, string Name, decimal Amount);
    public sealed record IncomeStatement(
        IReadOnlyList<StatementLine> Revenue,
        IReadOnlyList<StatementLine> Expenses,
        decimal TotalRevenue,
        decimal TotalExpenses,
        decimal NetProfit);

    public sealed record BalanceSheet(
        IReadOnlyList<StatementLine> Assets,
        IReadOnlyList<StatementLine> Liabilities,
        IReadOnlyList<StatementLine> Equity,
        decimal TotalAssets,
        decimal TotalLiabilities,
        decimal TotalEquity,
        decimal NetProfit,
        decimal ContingentGuarantees = 0m)
    {
        /// <summary>الأرباح المرحّلة تُضاف إلى جانب الالتزامات وحقوق الملكية حتى تتوازن الميزانية.</summary>
        public decimal TotalLiabilitiesAndEquity => decimal.Round(TotalLiabilities + TotalEquity + NetProfit, 2);
        public bool Balanced => Math.Abs(TotalAssets - TotalLiabilitiesAndEquity) < 0.005m;
    }

    public sealed record CashFlowLine(string Label, decimal Amount);
    public sealed record CashFlow(
        decimal Opening,
        IReadOnlyList<CashFlowLine> Lines,
        decimal Closing)
    {
        public decimal Net => decimal.Round(Closing - Opening, 2);
    }

    public sealed record CostCenterRow(string Center, decimal Revenue, decimal Expenses, decimal Cash, int Entries)
    {
        public decimal Net => decimal.Round(Revenue - Expenses, 2);
    }

    public sealed record AgeingBucket(string Label, decimal Amount, int Count);
    public sealed record Ageing(IReadOnlyList<AgeingBucket> Buckets, decimal Total, int Count);

    /// <summary>تصنيف الحساب من رقمه: 1 أصول، 2 التزامات، 3 حقوق ملكية، 4 إيرادات، 5 مصروفات.</summary>
    public static string ClassOf(string code) => string.IsNullOrEmpty(code) ? "other" : code[0] switch
    {
        '1' => "asset",
        '2' => "liab",
        '3' => "equity",
        '4' => "rev",
        '5' => "exp",
        _ => "other"
    };

    /// <summary>حسابات النقدية: 1010 وخزائن المكاتب 1010-NN والمحفظة 1030 والبنك 1012.</summary>
    public static bool IsCash(string code) => code == "1010" || code == "1030" || code == "1020" || code == "1012"
        || (code.StartsWith("1010-", StringComparison.Ordinal));

    public static string NameOf(string code)
    {
        var known = AccountingService.AccountName(code);
        if (known != code) return known;
        if (code.StartsWith("1010-", StringComparison.Ordinal)) return "خزينة مكتب " + code.Substring(5);
        return "حساب " + code;
    }

    private sealed record Loaded(string Date, int EntryId, string Code, decimal Debit, decimal Credit);

    /// <summary>سطور القيود في المدى [fromDate, toDateExclusive) — تواريخ نصية yyyy-MM-dd كما في الدفتر.</summary>
    private async Task<List<Loaded>> LoadAsync(string? fromDate, string? toDateExclusive, CancellationToken ct, int? companyId = null)
    {
        var entries = await _db.JournalEntries.AsNoTracking()
            .Where(e => companyId == null || e.CompanyId == companyId)
            .Select(e => new { e.Id, e.EntryDate }).ToListAsync(ct);
        var ids = entries
            .Where(e => (fromDate is null || string.CompareOrdinal(e.EntryDate ?? "", fromDate) >= 0)
                     && (toDateExclusive is null || string.CompareOrdinal(e.EntryDate ?? "", toDateExclusive) < 0))
            .ToDictionary(e => e.Id, e => e.EntryDate ?? "");
        if (ids.Count == 0) return new List<Loaded>();
        var keys = ids.Keys.ToList();
        var lines = await _db.JournalLines.AsNoTracking().Where(l => keys.Contains(l.JournalEntryId)).ToListAsync(ct);
        return lines.Select(l => new Loaded(ids[l.JournalEntryId], l.JournalEntryId, l.AccountCode ?? "", l.Debit, l.Credit)).ToList();
    }

    private static List<StatementLine> Group(IEnumerable<Loaded> lines, Func<Loaded, decimal> amount, string cls)
        => lines.Where(l => ClassOf(l.Code) == cls)
                .GroupBy(l => l.Code)
                .Select(g => new StatementLine(g.Key, NameOf(g.Key), decimal.Round(g.Sum(amount), 2)))
                .Where(l => Math.Abs(l.Amount) > 0.004m)
                .OrderByDescending(l => l.Amount).ThenBy(l => l.Code)
                .ToList();

    /// <summary>
    /// مراكز التكلفة: ربح كل حافلة/خط من القيود المرحّلة نفسها (الإيراد والمصروف والنقدية لكل مركز).
    /// القيد الذي حُفظ قبل وجود العمود يُستدل على مركزه من حركة الخزينة المرتبطة به — بلا تعديل أي قيد.
    /// </summary>
    public async Task<IReadOnlyList<CostCenterRow>> CostCentersAsync(string fromDate, string toDateExclusive, CancellationToken ct = default)
    {
        var entries = await _db.JournalEntries.AsNoTracking()
            .Select(e => new { e.Id, e.EntryDate, e.CostCenter, e.SourceType, e.SourceId })
            .ToListAsync(ct);
        var period = entries
            .Where(e => string.CompareOrdinal(e.EntryDate ?? "", fromDate) >= 0
                     && string.CompareOrdinal(e.EntryDate ?? "", toDateExclusive) < 0)
            .ToList();
        if (period.Count == 0) return Array.Empty<CostCenterRow>();

        var centers = period.Where(e => !string.IsNullOrWhiteSpace(e.CostCenter))
            .ToDictionary(e => e.Id, e => e.CostCenter!);

        // استدلال للماضي: حركة الخزينة ← الرحلة ← الحافلة والخط.
        var needMoves = period.Where(e => string.IsNullOrWhiteSpace(e.CostCenter) && e.SourceType == "treasury" && e.SourceId != null)
            .Select(e => new { e.Id, MoveId = int.TryParse(e.SourceId, out var v) ? v : 0 })
            .Where(x => x.MoveId > 0).ToList();
        if (needMoves.Count > 0)
        {
            var moveIds = needMoves.Select(x => x.MoveId).Distinct().ToList();
            var moves = await _db.TreasuryTransactions.AsNoTracking()
                .Where(m => moveIds.Contains(m.Id)).Select(m => new { m.Id, m.TripId }).ToListAsync(ct);
            var tripIds = moves.Where(m => m.TripId != null).Select(m => m.TripId!.Value).Distinct().ToList();
            var trips = await _db.Trips.AsNoTracking()
                .Where(t => tripIds.Contains(t.Id)).Select(t => new { t.Id, t.BusNumber, t.LineName }).ToListAsync(ct);
            var tripMap = trips.ToDictionary(t => t.Id, t => Center(t.BusNumber, t.LineName));
            var moveMap = moves.ToDictionary(m => m.Id, m => m.TripId is int id && tripMap.TryGetValue(id, out var c) ? c : null);
            foreach (var n in needMoves)
                if (moveMap.TryGetValue(n.MoveId, out var c) && c is not null) centers[n.Id] = c;
        }

        var keys = period.Select(e => e.Id).ToList();
        var lines = await _db.JournalLines.AsNoTracking().Where(l => keys.Contains(l.JournalEntryId)).ToListAsync(ct);
        var byEntry = lines.GroupBy(l => l.JournalEntryId).ToDictionary(g => g.Key, g => g.ToList());

        return period
            .Where(e => centers.ContainsKey(e.Id))
            .GroupBy(e => centers[e.Id])
            .Select(g =>
            {
                var mine = g.SelectMany(x => byEntry.TryGetValue(x.Id, out var ls) ? ls : new List<Domain.JournalLine>()).ToList();
                var rev = mine.Where(l => ClassOf(l.AccountCode) == "rev").Sum(l => l.Credit - l.Debit);
                var exp = mine.Where(l => ClassOf(l.AccountCode) == "exp").Sum(l => l.Debit - l.Credit);
                var cash = mine.Where(l => IsCash(l.AccountCode)).Sum(l => l.Debit - l.Credit);
                return new CostCenterRow(g.Key, decimal.Round(rev, 2), decimal.Round(exp, 2), decimal.Round(cash, 2), g.Count());
            })
            .OrderByDescending(r => r.Revenue + r.Expenses)
            .ToList();
    }

    private static string? Center(string? busNumber, string? lineName)
    {
        var bus = string.IsNullOrWhiteSpace(busNumber) ? null : "حافلة " + busNumber;
        var line = string.IsNullOrWhiteSpace(lineName) ? null : lineName;
        if (bus is null && line is null) return null;
        return bus is null ? line : line is null ? bus : bus + " · " + line;
    }

    /// <summary>قائمة الدخل: الإيرادات (دائن − مدين) ناقص المصروفات (مدين − دائن) في الفترة.</summary>
    public async Task<IncomeStatement> IncomeStatementAsync(string fromDate, string toDateExclusive, CancellationToken ct = default, int? companyId = null)
    {
        var lines = await LoadAsync(fromDate, toDateExclusive, ct, companyId);
        var rev = Group(lines, l => l.Credit - l.Debit, "rev");
        var exp = Group(lines, l => l.Debit - l.Credit, "exp");
        var totalRev = rev.Sum(l => l.Amount);
        var totalExp = exp.Sum(l => l.Amount);
        return new IncomeStatement(rev, exp, decimal.Round(totalRev, 2), decimal.Round(totalExp, 2),
            decimal.Round(totalRev - totalExp, 2));
    }

    /// <summary>الميزانية حتى تاريخ: الأصول والالتزامات وحقوق الملكية + صافي ربح الفترة كلها (مرحّل).</summary>
    public async Task<BalanceSheet> BalanceSheetAsync(string asOfDate, CancellationToken ct = default, int? companyId = null)
    {
        var asOfExclusive = DateTime.TryParse(asOfDate, out var d)
            ? d.AddDays(1).ToString("yyyy-MM-dd")
            : asOfDate;
        var lines = await LoadAsync(null, asOfExclusive, ct, companyId);
        var assets = Group(lines, l => l.Debit - l.Credit, "asset");
        var liab = Group(lines, l => l.Credit - l.Debit, "liab");
        var equity = Group(lines, l => l.Credit - l.Debit, "equity");
        var rev = lines.Where(l => ClassOf(l.Code) == "rev").Sum(l => l.Credit - l.Debit);
        var exp = lines.Where(l => ClassOf(l.Code) == "exp").Sum(l => l.Debit - l.Credit);
        // خطابات الضمان: التزام محتمل يُعرض بندًا منفصلًا ولا يدخل معادلة الميزانية،
        // فلا تُختل موازنتها. ويبقى ظاهرًا حتى يُحرَّر الخطاب من البنك (البند ١٢).
        var guarantees = await _db.Set<LetterOfGuarantee>().AsNoTracking()
            .Where(g => g.IsActive && g.ReleasedAt == null)
            .Select(g => g.Amount).ToListAsync(ct);
        return new BalanceSheet(assets, liab, equity,
            decimal.Round(assets.Sum(l => l.Amount), 2),
            decimal.Round(liab.Sum(l => l.Amount), 2),
            decimal.Round(equity.Sum(l => l.Amount), 2),
            decimal.Round(rev - exp, 2),
            decimal.Round(guarantees.Sum(), 2));
    }

    /// <summary>التدفق النقدي: حركة حسابات النقدية في الفترة، مصنّفة بالحساب المقابل في نفس القيد.</summary>
    public async Task<CashFlow> CashFlowAsync(string fromDate, string toDateExclusive, CancellationToken ct = default)
    {
        var opening = (await LoadAsync(null, fromDate, ct))
            .Where(l => IsCash(l.Code)).Sum(l => l.Debit - l.Credit);

        var entries = await _db.JournalEntries.AsNoTracking().Select(e => new { e.Id, e.EntryDate }).ToListAsync(ct);
        var periodIds = entries
            .Where(e => string.CompareOrdinal(e.EntryDate ?? "", fromDate) >= 0
                     && string.CompareOrdinal(e.EntryDate ?? "", toDateExclusive) < 0)
            .Select(e => e.Id).ToList();
        var lines = periodIds.Count == 0
            ? new List<Loaded>()
            : (await _db.JournalLines.AsNoTracking().Where(l => periodIds.Contains(l.JournalEntryId)).ToListAsync(ct))
                .Select(l => new Loaded("", l.JournalEntryId, l.AccountCode ?? "", l.Debit, l.Credit)).ToList();

        var buckets = new List<CashFlowLine>();
        decimal Sum(string label)
        {
            var total = 0m;
            foreach (var g in lines.GroupBy(l => l.EntryId))
            {
                var cash = g.Where(l => IsCash(l.Code)).ToList();
                if (cash.Count == 0) continue;
                var others = g.Where(l => !IsCash(l.Code)).Select(l => l.Code).ToList();
                var bucket = BucketOf(others);
                if (bucket != label) continue;
                total += cash.Sum(l => l.Debit - l.Credit);
            }
            return decimal.Round(total, 2);
        }

        foreach (var label in new[] { "تحصيلات تشغيلية (إيرادات)", "مدفوعات تشغيلية (مصروفات)", "ذمم وعملاء", "التزامات وتمويل", "حقوق ملكية", "تحويلات وأخرى" })
        {
            var v = Sum(label);
            if (Math.Abs(v) > 0.004m) buckets.Add(new CashFlowLine(label, v));
        }

        return new CashFlow(decimal.Round(opening, 2), buckets,
            decimal.Round(opening + buckets.Sum(b => b.Amount), 2));
    }

    private static string BucketOf(IReadOnlyList<string> counterpartCodes)
    {
        if (counterpartCodes.Count == 0) return "تحويلات وأخرى";
        if (counterpartCodes.Any(c => ClassOf(c) == "rev")) return "تحصيلات تشغيلية (إيرادات)";
        if (counterpartCodes.Any(c => ClassOf(c) == "exp")) return "مدفوعات تشغيلية (مصروفات)";
        if (counterpartCodes.Any(c => ClassOf(c) == "liab")) return "التزامات وتمويل";
        if (counterpartCodes.Any(c => ClassOf(c) == "equity")) return "حقوق ملكية";
        if (counterpartCodes.Any(c => ClassOf(c) == "asset")) return "ذمم وعملاء";
        return "تحويلات وأخرى";
    }

    /// <summary>
    /// أعمار ديون العملاء: المتبقي على التذاكر غير الملغاة، مقسّمًا بعمر الرحلة عن اليوم.
    /// المصدر هو التذاكر (المستند) لا الدفتر، لأن الدفتر لا يحمل تفصيل الراكب.
    /// </summary>
    public async Task<Ageing> ReceivableAgeingAsync(CancellationToken ct = default)
    {
        var tickets = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status != Domain.TicketStatus.Cancelled && !t.IsFree)
            .Select(t => new { t.Id, t.Price, t.Discount, t.BagAmount, t.PaidAmount, t.TripId })
            .ToListAsync(ct);
        var trips = (await _db.Trips.AsNoTracking().Select(t => new { t.Id, t.DepartureAtUtc }).ToListAsync(ct))
            .ToDictionary(t => t.Id, t => t.DepartureAtUtc);
        var today = _clock.UtcNow.AddHours(2).Date; // القاهرة UTC+2
        var buckets = new (string Label, int From, int To)[]
        {
            ("لم تستحق بعد", int.MinValue, 0),
            ("متأخر ١–٣٠ يومًا", 1, 30),
            ("متأخر ٣١–٦٠ يومًا", 31, 60),
            ("متأخر ٦١–٩٠ يومًا", 61, 90),
            ("أكثر من ٩٠ يومًا", 91, int.MaxValue)
        };
        var amounts = new Dictionary<string, (decimal Amount, int Count)>();
        foreach (var b in buckets) amounts[b.Label] = (0m, 0);
        foreach (var t in tickets)
        {
            var due = decimal.Round(t.Price - t.Discount + t.BagAmount - t.PaidAmount, 2);
            if (due <= 0) continue;
            var age = trips.TryGetValue(t.TripId, out var dep) ? (today - dep.Date).Days : 0;
            var bucket = buckets.First(b => age >= b.From && age <= b.To);
            var cur = amounts[bucket.Label];
            amounts[bucket.Label] = (cur.Amount + due, cur.Count + 1);
        }
        var rows = buckets.Select(b => new AgeingBucket(b.Label, decimal.Round(amounts[b.Label].Amount, 2), amounts[b.Label].Count)).ToList();
        return new Ageing(rows, decimal.Round(rows.Sum(r => r.Amount), 2), rows.Sum(r => r.Count));
    }
}
