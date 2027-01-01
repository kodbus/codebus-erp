using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// المحاسبة: دفتر يومية مزدوج، ميزان مراجعة، مطابقة الخزينة مع حساب النقدية، وقفل فترة
/// يمنع أي حركة أو قيد بتاريخ مقفول. لا يُقبل قيد غير متوازن، ولا قيد داخل فترة مقفولة.
/// </summary>
public sealed class AccountingService
{
    public const string LockThroughKey = "accounts.lockThrough";
    public const string CashAccount = "1010";
    /// <summary>حساب البنك (قرار المالك ٢٥ ديسمبر: تحصيل الشيك البنكي مدين ١٠٢٠).</summary>
    public const string BankAccount = "1020";

    /// <summary>حساب المحفظة الإلكترونية — مجموعة النقدية (١٠١x)، تُرحَّل إليه حركات المحفظة وحدها.</summary>
    public const string WalletAccount = "1030";

    /// <summary>حساب خزينة مستقل لكل مكتب تحت الأب 1010 (مثال: 1010-01 للمكتب الرئيسي).</summary>
    public static string OfficeCashCode(int officeId) => "1010-" + officeId.ToString("00");

    public async Task<IReadOnlyList<(string Code, string Name)>> OfficeCashAccountsAsync(CancellationToken ct = default)
        => await OfficeCashAccountsAsync(false, ct);

    /// <summary>
    /// حسابات خزائن المكاتب (1010-NN). `includeInactive` لازمة لقراءة القيود القديمة:
    /// مكتب أُوقف أو حُذف يبقى له كود في اليومية، فلا يجوز أن يظهر «حساب غير معرّف».
    /// </summary>
    public async Task<IReadOnlyList<(string Code, string Name)>> OfficeCashAccountsAsync(bool includeInactive, CancellationToken ct = default)
    {
        var q = _db.Offices.AsNoTracking().AsQueryable();
        if (!includeInactive) q = q.Where(o => o.IsActive);
        var offices = OfficeOrdering.Sort(await q.ToListAsync(ct))
            .OrderBy(o => o.IsActive ? 0 : 1).Select(o => new { o.Id, o.Name }).ToList();
        return offices.Select(o => (OfficeCashCode(o.Id), "خزينة " + o.Name)).ToList();
    }

    /// <summary>صف مطابقة لكل خزينة (القديمة: V.recon) — حركة الخزينة مقابل حركة حساب النقدية في القيود.</summary>
    public sealed record OfficeReconRow(string OfficeName, string AccountCode, decimal BoxMovement, decimal LedgerMovement, int OfficeId = 0)
    {
        public decimal Difference => decimal.Round(BoxMovement - LedgerMovement, 2);
    }

    /// <summary>إجمالي حركة الخزينة وإجمالي حركة حساب النقدية في القيود — للمقارنة الكلية.</summary>
    public decimal BoxTotal { get; private set; }
    public decimal LedgerTotal { get; private set; }

    public async Task<IReadOnlyList<OfficeReconRow>> ReconcileByOfficeAsync(CancellationToken ct = default)
    {
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        var txs = await _db.TreasuryTransactions.AsNoTracking()
            .Select(t => new { t.OfficeId, t.Direction, t.Amount, t.Id }).ToListAsync(ct);
        var lines = await _db.JournalLines.AsNoTracking()
            .Join(_db.JournalEntries.AsNoTracking(), l => l.JournalEntryId, e => e.Id, (l, e) => new { l.AccountCode, l.Debit, l.Credit, e.SourceType, e.SourceId })
            // حساب المحفظة الإلكترونية 1011 جزء من النقدية (مجموعة ١٠١x) فيدخل في المطابقة.
            .Where(x => x.AccountCode == CashAccount || x.AccountCode == WalletAccount || x.AccountCode.StartsWith(CashAccount + "-"))
            .ToListAsync(ct);
        // ربط سطر القيد بحركة الخزينة عبر المصدر (ticket/refund/cash/collect/transfer) لتحديد الخزينة.
        var txOffice = txs.Where(t => t.OfficeId.HasValue).ToDictionary(t => t.Id, t => t.OfficeId!.Value);
        var ledgerByOffice = new Dictionary<int, decimal>();
        foreach (var l in lines)
        {
            var net = l.Debit - l.Credit;
            // سطر خزينة مكتب (1010-XX): المكتب من كود الحساب نفسه.
            if (l.AccountCode.StartsWith(CashAccount + "-") && int.TryParse(l.AccountCode[(CashAccount.Length + 1)..], out var codeOffice))
            {
                ledgerByOffice[codeOffice] = ledgerByOffice.GetValueOrDefault(codeOffice) + net;
                continue;
            }
            // سطر الحساب العام 1010: يُربط بحركة الخزينة عبر معرّف المصدر.
            if (!int.TryParse(l.SourceId, out var src)) continue;
            if (!txOffice.TryGetValue(src, out var ofc)) continue;
            ledgerByOffice[ofc] = ledgerByOffice.GetValueOrDefault(ofc) + net;
        }
        var rows = new List<OfficeReconRow>();
        foreach (var o in offices)
        {
            var box = txs.Where(t => t.OfficeId == o.Id).Sum(t => t.Direction == LedgerDirection.In ? t.Amount : -t.Amount);
            if (box == 0 && !ledgerByOffice.ContainsKey(o.Id)) continue;
            // كود حساب الخزنة نفسه (1010-28 مثلًا) لا الأب 1010 — حتى يطابق ما في دليل الحسابات.
            rows.Add(new OfficeReconRow(o.Name, OfficeCashCode(o.Id), decimal.Round(box, 2), decimal.Round(ledgerByOffice.GetValueOrDefault(o.Id), 2), o.Id));
        }
        BoxTotal = decimal.Round(txs.Sum(t => t.Direction == LedgerDirection.In ? t.Amount : -t.Amount), 2);
        LedgerTotal = decimal.Round(lines.Sum(l => l.Debit - l.Credit), 2);
        return rows.OrderBy(r => r.OfficeName).ToList();
    }

    public static readonly (string Code, string Name)[] Accounts =
    {
        ("1010", "نقدية"),
        ("1012", "خزينة مكتب طهطا"),
        ("1020", "بنك"),
        ("1030", "محفظة إلكترونية"),
        ("1100", "ذمم مدينة (عملاء)"),
        ("1130", "مخزون قطع الغيار"),
        ("1200", "الحافلات"),
        ("1290", "مجمع إهلاك الحافلات"),
        ("3010", "رأس المال"),
        ("2010", "موردون (دائنون)"),
        ("2020", "تأمينات اجتماعية مستحقة"),
        ("2030", "ضريبة القيمة المضافة المستحقة"),
        ("3020", "أرباح مرحّلة"),
        ("4010", "إيراد تذاكر"),
        ("4020", "إيراد شحن"),
        ("5010", "وقود"),
        ("5020", "صيانة مركبات"),
        ("5030", "قطع غيار"),
        ("5040", "إيجار"),
        ("5050", "مصروفات مرتبات"),
        ("5060", "مصروفات إدارية"),
        ("5070", "مردودات"),
        ("5080", "مصروف سولار الحافلات"),
        ("5090", "عمولات بتروآب"),
        ("5100", "مصروف إهلاك"),
        ("5095", "فروق تسوية نقدية")
    };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly SettingsService _settings;

    public AccountingService(CodeBusDbContext db, IAppClock clock, AuditService audit, SettingsService settings)
    {
        _db = db; _clock = clock; _audit = audit; _settings = settings;
    }

    public static string AccountName(string code)
    {
        var hit = Accounts.FirstOrDefault(a => a.Code == code);
        if (!string.IsNullOrWhiteSpace(hit.Name)) return hit.Name;
        var seed = AccountService.Seed.FirstOrDefault(a => a.Code == code);
        if (!string.IsNullOrWhiteSpace(seed.Name)) return seed.Name;
        return code;
    }

    /// <summary>«1130 مخزون قطع الغيار» — أو الكود وحده إن لم يُعرف اسمه، بلا تكرار.</summary>
    public static string AccountLabel(string code)
    {
        var name = AccountName(code);
        return string.IsNullOrWhiteSpace(name) || name == code ? code : code + " " + name;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS JournalEntries (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  EntryDate TEXT NOT NULL,
  CreatedAtUtc TEXT NOT NULL,
  Memo TEXT NOT NULL DEFAULT '',
  SourceType TEXT NOT NULL DEFAULT 'manual',
  SourceId TEXT NULL,
  OfficeId INTEGER NULL,
  CreatedBy TEXT NOT NULL DEFAULT '',
  Reference TEXT NOT NULL DEFAULT '',
  CostCenter TEXT NULL);", ct);

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS JournalLines (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  JournalEntryId INTEGER NOT NULL,
  AccountCode TEXT NOT NULL,
  Debit TEXT NOT NULL DEFAULT '0',
  Credit TEXT NOT NULL DEFAULT '0',
  Memo TEXT NOT NULL DEFAULT '');", ct);

        // ترقية آمنة: عمود مركز التكلفة لقاعدة قائمة.
        try { await _db.Database.ExecuteSqlRawAsync("ALTER TABLE \"JournalEntries\" ADD COLUMN \"CostCenter\" TEXT NULL;", ct); }
        catch { /* العمود موجود بالفعل */ }

        // حركات خزينة مستوردة لها قيد مطابق أصلًا: تُسجَّل هنا حتى لا يعيد الترحيل التلقائي ترحيلها.
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS TreasuryPostingSkips (
  TransactionId INTEGER NOT NULL PRIMARY KEY,
  Reason TEXT NOT NULL DEFAULT '',
  CreatedAtUtc TEXT NOT NULL DEFAULT '');", ct);
    }

    /// <summary>تاريخ مقفل؟ أي حركة أو قيد بتاريخه ≤ تاريخ القفل يُرفض.</summary>
    public async Task<string?> LockDateAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(LockThroughKey, string.Empty, ct);
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    public async Task<bool> IsLockedAsync(DateTime occurredAtUtc, CancellationToken ct = default)
    {
        var locked = await LockDateAsync(ct);
        if (locked is null) return false;
        var date = Fmt.ToCairo(occurredAtUtc).ToString("yyyy-MM-dd");
        return string.CompareOrdinal(date, locked) <= 0;
    }

    public async Task<OperationResult> SetLockAsync(Actor actor, string? date, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("قفل الحسابات من صلاحية المالك فقط.", "forbidden");

        var value = (date ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            await _settings.SetAsync(LockThroughKey, string.Empty, ct);
            _audit.Log(actor, "فتح الحسابات", "Accounts", null, "أُلغي قفل الفترة");
            await _db.SaveChangesAsync(ct);
            return OperationResult.Ok();
        }

        if (!DateTime.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            return OperationResult.Fail("تاريخ القفل غير صحيح.", "invalid_date");

        await _settings.SetAsync(LockThroughKey, value, ct);
        _audit.Log(actor, "قفل الحسابات", "Accounts", value, $"قُفلت الحسابات حتى {value}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>ميزان المراجعة: مجموع المدين والدائن لكل حساب، والرصيد.</summary>
    public Task<TrialBalance> TrialBalanceAsync(CancellationToken ct = default)
        => TrialBalanceRangeAsync(null, null, ct);

    /// <summary>ميزان المراجعة لفترة (القديمة: ميزان من تاريخ إلى تاريخ، الافتراضي آخر ٦٠ يومًا).</summary>
    public async Task<TrialBalance> TrialBalanceRangeAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        List<Domain.JournalLine> lines;
        if (fromUtc is null && toUtc is null)
        {
            lines = await _db.JournalLines.AsNoTracking().ToListAsync(ct);
        }
        else
        {
            // تاريخ القيد محفوظ نصًا (yyyy-MM-dd) كما في القديمة، فتُقارن النصوص بعد جلبها.
            var fromS = fromUtc?.ToString("yyyy-MM-dd") ?? "";
            var toS = toUtc?.ToString("yyyy-MM-dd") ?? "9999-12-31";
            var all = await _db.JournalEntries.AsNoTracking().Select(e => new { e.Id, e.EntryDate }).ToListAsync(ct);
            var entries = all.Where(e => string.CompareOrdinal(e.EntryDate ?? "", fromS) >= 0
                                      && string.CompareOrdinal(e.EntryDate ?? "", toS) < 0)
                             .Select(e => e.Id).ToList();
            lines = await _db.JournalLines.AsNoTracking().Where(l => entries.Contains(l.JournalEntryId)).ToListAsync(ct);
        }
        var rows = Accounts.Select(a =>
        {
            var mine = lines.Where(l => l.AccountCode == a.Code).ToList();
            var dr = mine.Sum(l => l.Debit);
            var cr = mine.Sum(l => l.Credit);
            return new TrialBalanceRow(a.Code, a.Name, dr, cr, dr - cr, mine.Count);
        }).ToList();

        var officeAccounts = await OfficeCashAccountsAsync(includeInactive: true, ct);
        foreach (var (code, name) in officeAccounts)
        {
            var mine = lines.Where(l => l.AccountCode == code).ToList();
            rows.Add(new TrialBalanceRow(code, name, mine.Sum(l => l.Debit), mine.Sum(l => l.Credit),
                mine.Sum(l => l.Debit - l.Credit), mine.Count));
        }

        var known = Accounts.Select(a => a.Code).Concat(officeAccounts.Select(o => o.Code)).ToHashSet();
        foreach (var group in lines.Where(l => !known.Contains(l.AccountCode)).GroupBy(l => l.AccountCode))
        {
            var dr = group.Sum(l => l.Debit);
            var cr = group.Sum(l => l.Credit);
            rows.Add(new TrialBalanceRow(group.Key, "حساب غير معرّف", dr, cr, dr - cr, group.Count()));
        }

        return new TrialBalance(rows, rows.Sum(r => r.Debit), rows.Sum(r => r.Credit));
    }

    /// <summary>
    /// إجماليات الشهر **من اليومية** — نفس مصدر ميزان المراجعة والدفاتر (قاعدة المالك: مصدر واحد).
    /// الإيراد = دائن 4010 و4020 ناقص مدينهما (المردودات على 5070 تبقى مصروفًا كما هي مرحلة).
    /// المصروف = مدين الحسابات 5xxx ناقص دائنها.
    /// </summary>
    public async Task<(decimal Revenue, decimal Expense, int Entries)> JournalTotalsAsync(string fromDate, string toDate, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var entries = await _db.JournalEntries.AsNoTracking()
            .Where(e => string.Compare(e.EntryDate, fromDate) >= 0 && string.Compare(e.EntryDate, toDate) <= 0)
            .Select(e => e.Id).ToListAsync(ct);
        if (entries.Count == 0) return (0m, 0m, 0);
        var lines = await _db.JournalLines.AsNoTracking().Where(l => entries.Contains(l.JournalEntryId)).ToListAsync(ct);

        var revenue = lines.Where(l => l.AccountCode == "4010" || l.AccountCode == "4020")
                           .Sum(l => l.Credit - l.Debit);
        var expense = lines.Where(l => l.AccountCode.StartsWith("5"))
                           .Sum(l => l.Debit - l.Credit);
        return (decimal.Round(revenue, 2), decimal.Round(expense, 2), entries.Count);
    }

    public sealed record AccountLine(int EntryId, string Date, string Reference, string Memo, decimal Debit, decimal Credit);

    /// <summary>
    /// كشف حساب من اليومية: كل سطور حساب واحد مع مرجع القيد وبيانه، وإجمالي المدين والدائن.
    /// (أمر main ٢٧ ديسمبر: لسرد القيود التي تُنتج رصيدًا سالبًا بدقة، بدل الاعتماد على آخر ١٥٠ قيدًا.)
    /// </summary>
    public async Task<(IReadOnlyList<AccountLine> Lines, decimal Debit, decimal Credit)> AccountLedgerAsync(
        string code, string? fromDate = null, string? toDate = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var c = (code ?? "").Trim();
        if (c.Length == 0) return (Array.Empty<AccountLine>(), 0m, 0m);
        var q = _db.JournalLines.AsNoTracking().Where(l => l.AccountCode == c);
        var lines = await q.ToListAsync(ct);
        var ids = lines.Select(l => l.JournalEntryId).Distinct().ToList();
        var entries = await _db.JournalEntries.AsNoTracking().Where(e => ids.Contains(e.Id))
            .Select(e => new { e.Id, e.EntryDate, e.Reference, e.Memo }).ToListAsync(ct);
        var map = entries.ToDictionary(e => e.Id);
        var rows = lines
            .Where(l => map.ContainsKey(l.JournalEntryId))
            .Select(l => new AccountLine(l.JournalEntryId, map[l.JournalEntryId].EntryDate ?? "",
                map[l.JournalEntryId].Reference ?? "", map[l.JournalEntryId].Memo ?? "", l.Debit, l.Credit))
            .Where(r => (fromDate is null || string.CompareOrdinal(r.Date, fromDate) >= 0)
                     && (toDate is null || string.CompareOrdinal(r.Date, toDate) <= 0))
            .OrderBy(r => r.Date).ThenBy(r => r.EntryId).ToList();
        return (rows, decimal.Round(rows.Sum(r => r.Debit), 2), decimal.Round(rows.Sum(r => r.Credit), 2));
    }

    /// <summary>قياس آخر نداء لـRecentAsync (ensure/entries/lines) — للمالك وحده عبر ?trace=1، لا يُعرض في الشاشة.</summary>
    public string? LastRecentTrace { get; private set; }

    public async Task<IReadOnlyList<JournalEntry>> RecentAsync(int take = 100, CancellationToken ct = default)
    {
        var trace = new System.Diagnostics.Stopwatch();
        var parts = new List<string>();
        trace.Start();
        await EnsureTablesAsync(ct);
        parts.Add("ensure=" + trace.ElapsedMilliseconds);
        trace.Restart();
        var entries = await _db.JournalEntries.AsNoTracking()
            .OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.Id).Take(take).ToListAsync(ct);
        parts.Add("entries=" + trace.ElapsedMilliseconds + "/n" + entries.Count);
        trace.Restart();
        var ids = entries.Select(e => e.Id).ToList();
        var lines = await _db.JournalLines.AsNoTracking().Where(l => ids.Contains(l.JournalEntryId)).ToListAsync(ct);
        parts.Add("lines=" + trace.ElapsedMilliseconds + "/n" + lines.Count);
        LastRecentTrace = string.Join(",", parts);
        foreach (var e in entries) e.Lines = lines.Where(l => l.JournalEntryId == e.Id).OrderBy(l => l.Id).ToList();
        return entries;
    }

    /// <summary>
    /// تصحيح مركز تكلفة قيد قائم (أمر main ٢٨ ديسمبر): لا يُعدَّل الأصل ولا تاريخه.
    /// يُضاف قيد إعادة تصنيف بنفس المبلغ على نفس الحساب (مدين/دائن) بمركز التكلفة الصحيح،
    /// فتبقى الأرصدة والميزان كما هي ويتحمّل مركز تكلفة الحافلة نصيبه.
    /// </summary>
    public async Task<OperationResult<(string Reference, string CostCenter, decimal Amount)>>
        RetagCostCenterAsync(Actor actor, string? originalReference, string? costCenter, CancellationToken ct = default)
    {
        var originalRef = (originalReference ?? string.Empty).Trim();
        var cc = (costCenter ?? string.Empty).Trim();
        if (originalRef.Length == 0) return OperationResult<(string, string, decimal)>.Fail("مرجع القيد الأصلي مطلوب.", "ref_required");
        if (cc.Length == 0) return OperationResult<(string, string, decimal)>.Fail("مركز التكلفة مطلوب.", "cc_required");

        await EnsureTablesAsync(ct);
        var entry = await _db.JournalEntries.Include(e => e.Lines).FirstOrDefaultAsync(e => e.Reference == originalRef, ct);
        if (entry is null) return OperationResult<(string, string, decimal)>.Fail($"لا يوجد قيد بالمرجع {originalRef}.", "not_found");
        if (entry.Reference.StartsWith("JE-CC-", StringComparison.Ordinal))
            return OperationResult<(string, string, decimal)>.Fail("هذا قيد تصحيح مركز تكلفة.", "is_correction");
        var already = await _db.JournalEntries.AsNoTracking().AnyAsync(e => e.Reference == "JE-CC-" + originalRef, ct);
        if (already) return OperationResult<(string, string, decimal)>.Fail("سبق تصحيح مركز تكلفة هذا القيد.", "already_fixed");

        var expense = entry.Lines.Where(l => l.Debit > 0).OrderByDescending(l => l.Debit).FirstOrDefault();
        if (expense is null) return OperationResult<(string, string, decimal)>.Fail("لا سطر مدين في القيد.", "no_debit");
        var amount = decimal.Round(expense.Debit, 2);
        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");

        var created = await AddEntryAsync(actor, today,
            $"تصحيح مركز تكلفة — أصل {originalRef} بمبلغ {Fmt.Money(amount)} — مركز التكلفة «{cc}»",
            new[]
            {
                (Code: expense.AccountCode, Debit: amount, Credit: 0m, Memo: $"إعادة تصنيف على مركز تكلفة {cc} — أصل {originalRef}"),
                (Code: expense.AccountCode, Debit: 0m, Credit: amount, Memo: $"عكس بلا مركز تكلفة — أصل {originalRef}")
            }, entry.OfficeId, ct);
        if (!created.Succeeded) return OperationResult<(string, string, decimal)>.Fail(created.Error ?? "فشل التصحيح.", "failed");

        created.Value!.Reference = "JE-CC-" + originalRef;
        created.Value.SourceType = "adjust";
        created.Value.SourceId = originalRef;
        created.Value.CostCenter = cc;
        _audit.Log(actor, "تصحيح مركز تكلفة قيد", "JournalEntry", originalRef,
            $"أصل {originalRef} بمبلغ {Fmt.Money(amount)} · مركز التكلفة «{cc}» · القيد {created.Value.Reference}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<(string, string, decimal)>.Ok((created.Value.Reference, cc, amount));
    }

    /// <summary>
    /// تصحيح نسبة ردّ إلى خزينة مكتب البيع (أمر main ٢٨ ديسمبر): لا يُعدَّل القيد الأصلي ولا تاريخه،
    /// بل يُعكس صراحةً على خزينته الخطأ ثم يُعاد تسجيله على خزينة المكتب الصحيحة بنفس المبلغ والمرجع،
    /// بتاريخ يوم التصحيح، مع سطر تدقيق لكل قيد. العملية مقيّدة بأن لا تُنفَّذ مرتين على الأصل نفسه.
    /// </summary>
    public async Task<OperationResult<(string Reversal, string ReRecord, string FromAccount, string ToAccount, decimal Amount)>>
        CorrectRefundCashboxAsync(Actor actor, string? originalReference, string? targetAccount, string? reason, CancellationToken ct = default)
    {
        var originalRef = (originalReference ?? string.Empty).Trim();
        var target = (targetAccount ?? string.Empty).Trim();
        if (originalRef.Length == 0) return OperationResult<(string, string, string, string, decimal)>.Fail("مرجع القيد الأصلي مطلوب.", "ref_required");
        if (!target.StartsWith("1010", StringComparison.Ordinal))
            return OperationResult<(string, string, string, string, decimal)>.Fail("الخزينة الهدف يجب أن تكون حسابًا 1010-xx.", "bad_target");

        await EnsureTablesAsync(ct);
        var entry = await _db.JournalEntries.Include(e => e.Lines)
            .FirstOrDefaultAsync(e => e.Reference == originalRef, ct);
        if (entry is null) return OperationResult<(string, string, string, string, decimal)>.Fail($"لا يوجد قيد بالمرجع {originalRef}.", "not_found");
        if (entry.Memo.Contains("تصحيح نسبة الخزينة", StringComparison.Ordinal))
            return OperationResult<(string, string, string, string, decimal)>.Fail("هذا القيد نفسه قيد تصحيح — لا يُصحَّح.", "is_correction");
        if (!entry.Memo.Contains("رد قيمة تذكرة", StringComparison.Ordinal))
            return OperationResult<(string, string, string, string, decimal)>.Fail("القيد ليس ردّ تذكرة — لا يُمسّ.", "not_refund");

        var cashLine = entry.Lines.FirstOrDefault(l => l.AccountCode.StartsWith("1010", StringComparison.Ordinal));
        if (cashLine is null) return OperationResult<(string, string, string, string, decimal)>.Fail("لا سطر خزينة في القيد.", "no_cash_line");
        var fromAccount = cashLine.AccountCode;
        var amount = decimal.Round(cashLine.Debit > 0 ? cashLine.Debit : cashLine.Credit, 2);
        if (amount <= 0) return OperationResult<(string, string, string, string, decimal)>.Fail("مبلغ القيد صفر.", "zero_amount");
        if (string.Equals(fromAccount, target, StringComparison.OrdinalIgnoreCase))
            return OperationResult<(string, string, string, string, decimal)>.Fail("الخزينة الحالية هي الهدف نفسه.", "same_account");

        var already = await _db.JournalEntries.AsNoTracking()
            .AnyAsync(e => e.Reference.StartsWith("JE-FIX-" + originalRef), ct);
        if (already) return OperationResult<(string, string, string, string, decimal)>.Fail("سبق تصحيح هذا القيد.", "already_fixed");

        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        var why = string.IsNullOrWhiteSpace(reason) ? "تصحيح نسبة الخزينة إلى مكتب البيع" : reason!.Trim();

        // ١) عكس الأثر على الخزينة الخطأ (مدين خزينة الخطأ / دائن مردودات)
        var reversal = await AddEntryAsync(actor, today,
            $"قيد عكسي — {why} — أصل {originalRef} بمبلغ {Fmt.Money(amount)}",
            new[]
            {
                (Code: fromAccount, Debit: amount, Credit: 0m, Memo: $"عكس ردّ على {fromAccount} — أصل {originalRef}"),
                (Code: "5070", Debit: 0m, Credit: amount, Memo: $"عكس مردودات — أصل {originalRef}")
            }, entry.OfficeId, ct);
        if (!reversal.Succeeded) return OperationResult<(string, string, string, string, decimal)>.Fail(reversal.Error ?? "فشل العكس.", "reversal_failed");
        reversal.Value!.Reference = "JE-FIX-" + originalRef;
        reversal.Value.SourceType = "adjust";
        reversal.Value.SourceId = originalRef;

        // ٢) إعادة تسجيله على خزينة مكتب البيع (مدين مردودات / دائن الخزينة الصحيحة)
        var rerecord = await AddEntryAsync(actor, today,
            $"{why} — إعادة تسجيل أصل {originalRef} على {target} بمبلغ {Fmt.Money(amount)}",
            new[]
            {
                (Code: "5070", Debit: amount, Credit: 0m, Memo: $"مردودات أصل {originalRef} على الخزينة الصحيحة"),
                (Code: target, Debit: 0m, Credit: amount, Memo: $"ردّ تذكرة أصل {originalRef} على {target}")
            }, entry.OfficeId, ct);
        if (!rerecord.Succeeded) return OperationResult<(string, string, string, string, decimal)>.Fail(rerecord.Error ?? "فشل إعادة التسجيل.", "rerecord_failed");
        rerecord.Value!.Reference = "JE-FIX-" + originalRef + "-R";
        rerecord.Value.SourceType = "adjust";
        rerecord.Value.SourceId = originalRef;

        _audit.Log(actor, "تصحيح نسبة الخزينة إلى مكتب البيع", "JournalEntry", originalRef,
            $"{why} · أصل {originalRef} بمبلغ {Fmt.Money(amount)} · من {fromAccount} إلى {target} · العكس {reversal.Value.Reference} · الإعادة {rerecord.Value.Reference}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<(string, string, string, string, decimal)>.Ok((reversal.Value.Reference, rerecord.Value.Reference, fromAccount, target, amount));
    }

    /// <summary>قيد يدوي: لا يُقبل إلا متوازنًا (مدين = دائن) وبسطرين على الأقل وخارج الفترة المقفولة.</summary>
    public async Task<OperationResult<JournalEntry>> AddEntryAsync(
        Actor actor, string? date, string? memo, IReadOnlyList<(string Code, decimal Debit, decimal Credit, string? Memo)> lines,
        int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<JournalEntry>.Fail("إضافة قيد من صلاحية المالك أو المحاسب.", "forbidden");

        var d = (date ?? string.Empty).Trim();
        if (d.Length == 0) d = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        if (!DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
            return OperationResult<JournalEntry>.Fail("تاريخ القيد غير صحيح.", "invalid_date");

        var locked = await LockDateAsync(ct);
        if (locked is not null && string.CompareOrdinal(d, locked) <= 0)
            return OperationResult<JournalEntry>.Fail($"الفترة مقفولة حتى {locked}. لا يُقبل قيد بتاريخ {d}.", "period_locked");

        var clean = (lines ?? Array.Empty<(string, decimal, decimal, string?)>())
            .Where(l => l.Debit != 0 || l.Credit != 0).ToList();
        if (clean.Count < 2) return OperationResult<JournalEntry>.Fail("القيد يحتاج سطرين على الأقل.", "too_few_lines");
        if (clean.Any(l => l.Debit < 0 || l.Credit < 0))
            return OperationResult<JournalEntry>.Fail("لا مبالغ سالبة في القيد.", "negative_amount");
        if (clean.Any(l => l.Debit != 0 && l.Credit != 0))
            return OperationResult<JournalEntry>.Fail("السطر إمّا مدين وإمّا دائن، لا الاثنان.", "both_sides");
        // الحساب يُعتمد إن كان في الدليل المحفوظ في قاعدة البيانات (لا القائمة الثابتة وحدها)،
        // فالحسابات المضافة من الشاشات (تأمينات · سولار · عمولات) تُرحَّل بلا حاجة لتعديل الكود.
        var knownCodes = await _db.Accounts.AsNoTracking().Select(a => a.Code).ToListAsync(ct);
        // أكواد خزائن المكاتب (1010-NN) حسابات حقيقية وليست في جدول الدليل: تُعتمد بلا «حساب غير معروف».
        var officeCodes = (await OfficeCashAccountsAsync(includeInactive: true, ct)).Select(o => o.Code).ToList();
        if (clean.Any(l => !Accounts.Any(a => a.Code == l.Code) && !knownCodes.Contains(l.Code) && !officeCodes.Contains(l.Code)))
            return OperationResult<JournalEntry>.Fail("حساب غير معروف في القيد — أضفه إلى دليل الحسابات أولًا.", "unknown_account");

        var dr = clean.Sum(l => l.Debit);
        var cr = clean.Sum(l => l.Credit);
        if (Math.Abs(dr - cr) > 0.005m)
            return OperationResult<JournalEntry>.Fail($"القيد غير متوازن: مدين {Fmt.Money(dr)} ودائن {Fmt.Money(cr)}.", "unbalanced");

        var entry = new JournalEntry
        {
            EntryDate = d,
            CreatedAtUtc = _clock.UtcNow,
            Memo = (memo ?? string.Empty).Trim(),
            SourceType = "manual",
            OfficeId = officeId,
            CreatedBy = actor.UserName,
            Reference = $"JE-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}"
        };
        _db.JournalEntries.Add(entry);
        await _db.SaveChangesAsync(ct);

        // السطور تُضاف إلى مجموعة القيد المتتبَّعة نفسها — لا تُضاف منفصلة ثم تُستبدل المجموعة،
        // لأن استبدال المجموعة يجعل EF يعتبر السطور القديمة محذوفة، فيرفضها قفل الحذف (عيب ٢٩ ديسمبر).
        foreach (var l in clean)
        {
            entry.Lines.Add(new JournalLine
            {
                JournalEntryId = entry.Id,
                AccountCode = l.Code,
                Debit = decimal.Round(l.Debit, 2),
                Credit = decimal.Round(l.Credit, 2),
                Memo = (l.Memo ?? string.Empty).Trim()
            });
        }
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "قيد يومية", "JournalEntry", entry.Id.ToString(),
            $"{entry.EntryDate} — {entry.Memo} — {Fmt.Money(dr)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<JournalEntry>.Ok(entry);
    }

    /// <summary>
    /// عكس قيد بمرجعه — للمالك وحده (أمر ٢٩ ديسمبر): لا تعديل على الأصل ولا حذف،
    /// بل قيد عكسي جديد بمرجع JE-FIX-&lt;الأصل&gt; وسطر تدقيق.
    /// </summary>
    public async Task<OperationResult<string>> ReverseEntryAsync(Actor actor, string? reference, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<string>.Fail("عكس قيد من صلاحية المالك وحده.", "forbidden");
        var rf = (reference ?? string.Empty).Trim();
        if (rf.Length == 0) return OperationResult<string>.Fail("مرجع القيد مطلوب.", "reference_required");
        var entry = await _db.JournalEntries.Include(e => e.Lines).FirstOrDefaultAsync(e => e.Reference == rf, ct);
        if (entry is null) return OperationResult<string>.Fail("لا قيد بهذا المرجع.", "not_found");
        if (entry.Lines.Count == 0) return OperationResult<string>.Fail("القيد بلا سطور — لا يُعكس.", "no_lines");
        if (await _db.JournalEntries.AnyAsync(e => e.Reference == "JE-FIX-" + rf, ct))
            return OperationResult<string>.Fail("سبق عكس هذا القيد.", "already_reversed");

        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        var why = string.IsNullOrWhiteSpace(reason) ? "تصحيح" : reason!.Trim();
        var rev = await AddEntryAsync(actor, today, $"قيد عكسي — {why} — أصل {rf}",
            entry.Lines.Select(l => (l.AccountCode, l.Credit, l.Debit, l.Memo)).ToList(), entry.OfficeId, ct);
        if (!rev.Succeeded) return OperationResult<string>.Fail(rev.Error, rev.Code);
        rev.Value!.Reference = "JE-FIX-" + rf;
        rev.Value.SourceType = "adjust";
        rev.Value.SourceId = rf;
        _audit.Log(actor, "عكس قيد بمرجعه", "JournalEntry", entry.Id.ToString(),
            $"أصل {rf} بمبلغ {Fmt.Money(entry.Lines.Sum(l => l.Debit))} — عكسي {rev.Value.Reference} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(rev.Value.Reference);
    }

    /// <summary>مطابقة: رصيد الخزينة الفعلي مقابل رصيد حساب النقدية في الدفتر.</summary>
    public async Task<Reconciliation> ReconcileAsync(int? officeId, CancellationToken ct = default)
    {
        var tb = await TrialBalanceAsync(ct);
        // حساب النقدية يشمل الحساب العام 1010 وحسابات خزائن المكاتب 1010-NN وحساب المحفظة الإلكترونية 1011.
        var cashRows = tb.Rows.Where(r => r.Code == CashAccount || r.Code == WalletAccount || r.Code.StartsWith(CashAccount + "-")).ToList();
        var treasuryRows = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => officeId == null || t.OfficeId == officeId)
            .Select(t => new { t.Direction, t.Amount }).ToListAsync(ct);
        var treasury = treasuryRows.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount)
                     - treasuryRows.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount);
        var book = cashRows.Sum(r => r.Balance);
        return new Reconciliation(treasury, book, treasury - book, treasuryRows.Count, cashRows.Sum(r => r.Lines));
    }
}

public sealed record TrialBalanceRow(string Code, string Name, decimal Debit, decimal Credit, decimal Balance, int Lines);

public sealed record TrialBalance(IReadOnlyList<TrialBalanceRow> Rows, decimal TotalDebit, decimal TotalCredit)
{
    public bool Balanced => Math.Abs(TotalDebit - TotalCredit) < 0.005m;
}

public sealed record Reconciliation(decimal Treasury, decimal Book, decimal Difference, int TreasuryMovements, int BookLines);
