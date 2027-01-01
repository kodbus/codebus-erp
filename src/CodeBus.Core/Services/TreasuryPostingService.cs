using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// ترحيل حركات الخزينة إلى اليومية: كل حركة لها قيد واحد فقط (مفتاح نوع+معرّف)،
/// فلا يُرحَّل شيء مرتين، والقيد يُنشأ في نفس دورة الحفظ التي أنشأت الحركة.
/// </summary>
public sealed class TreasuryPostingService
{
    public const string SourceType = "treasury";
    private readonly Data.CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public TreasuryPostingService(Data.CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    /// <summary>
    /// تخطيط الحركة: القيد العكسي يأخذ طرفي الحركة الأصلية معكوسين (مدين↔دائن)،
    /// فلا يُرحَّل ردّ مصروف كأنه إيراد. وما عدا ذلك يُخطَّط حسب الاتجاه والتصنيف.
    /// </summary>
    public static async Task<(string? Dr, string? Cr, string Memo)> MapAsync(Data.CodeBusDbContext db,
        TreasuryTransaction m, CancellationToken ct = default)
    {
        if (m.ReversalOfTransactionId is int originalId)
        {
            var original = await db.TreasuryTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == originalId, ct);
            if (original is not null)
            {
                var (dr, cr, memo) = Map(original, original.OfficeId);
                return (cr, dr, memo);
            }
        }
        var (boxDr, boxCr, boxMemo) = Map(m, m.OfficeId);
        // البند ٦٠: إن فعّل المالك «احتساب إيراد التذاكر عند قيام الرحلة» ذهب البيع إلى إيراد مقدم 2030
        // بدل 4010، ثم يُنقل إلى 4010 عند قيام الرحلة. مطفأ افتراضيًا: لا تغيير إطلاقًا.
        if (boxCr == "4010"
            && (await new SettingsService(db).GetAsync(DeferredRevenueService.EnabledKey, "0", ct)) == "1")
        {
            boxCr = DeferredRevenueService.DeferredAccount;
        }
        // الخزنة المرتبطة بحساب من دليل الحسابات تُرحَّل على حسابها؛ وغير المرتبطة تبقى على نقدية المكتب.
        if (m.CashBoxId is int boxId)
        {
            var code = await db.CashBoxes.AsNoTracking().Where(b => b.Id == boxId).Select(b => b.AccountCode).FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(code))
            {
                bool IsCashSide(string? c) => c == AccountingService.CashAccount || c == AccountingService.WalletAccount
                    || (c is not null && c.StartsWith(AccountingService.CashAccount + "-", StringComparison.Ordinal));
                if (m.Direction == LedgerDirection.In && IsCashSide(boxDr)) boxDr = code;
                else if (m.Direction == LedgerDirection.Out && IsCashSide(boxCr)) boxCr = code;
            }
        }
        return (boxDr, boxCr, boxMemo);
    }

    /// <summary>
    /// ترحيل حركات خزينة مُضافة في نفس الحفظة الحالية، داخل نفس المعاملة (طلب المالك ٢٤ ديسمبر:
    /// لا شيء يُرحَّل باليد). يُنادى من DbContext بعد الحفظ، فيصير لكل مستند قيده فورًا،
    /// وإن رجع المستند رجع قيده معه. لا يتكرر الترحيل (مفتاح: treasury + معرّف الحركة).
    /// </summary>
    public static async Task<int> PostNewAsync(Data.CodeBusDbContext db, IReadOnlyList<TreasuryTransaction> movements,
        IAppClock clock, CancellationToken ct = default)
    {
        if (movements.Count == 0) return 0;
        var posted = await db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == SourceType)
            .Select(e => e.SourceId).ToListAsync(ct);
        var done = posted.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var count = 0;
        foreach (var m in movements)
        {
            var key = m.Id.ToString();
            if (m.Id <= 0 || done.Contains(key)) continue;
            var (dr, cr, memo) = await MapAsync(db, m, ct);
            if (dr is null || cr is null) continue;
            var entry = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(m.OccurredAtUtc).ToString("yyyy-MM-dd"),
                CreatedAtUtc = clock.UtcNow,
                Memo = memo,
                SourceType = SourceType,
                SourceId = key,
                OfficeId = m.OfficeId,
                CreatedBy = "النظام",
                Reference = $"JE-T{m.Id}",
                CostCenter = await CostCenterForAsync(db, m, ct)
            };
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = dr, Debit = m.Amount, Credit = 0m, Memo = memo });
            // الضريبة (البند ٧): لا تُحسب إلا إذا فعّلها المالك لنوع المستند.
            // المبلغ المدفوع شامل: يُقسَّم إلى إيراد + ضريبة على حسابها، فلا يتضخم الإيراد.
            var revenueCredit = m.Amount;
            string? taxAccount = null;
            decimal taxAmount = 0m;
            if (m.Direction == LedgerDirection.In && (cr == "4010" || cr == "4020"))
            {
                var docType = cr == "4020" ? "shipment" : "ticket";
                var applied = await new TaxService(db, new SettingsService(db), clock).ApplyAsync(docType, m.Amount, ct);
                if (applied.HasTax)
                {
                    taxAmount = applied.TaxAmount;
                    taxAccount = applied.AccountCode;
                    revenueCredit = decimal.Round(m.Amount - taxAmount, 2);
                }
            }
            db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = cr, Debit = 0m, Credit = revenueCredit, Memo = memo });
            if (taxAccount is not null && taxAmount > 0)
                db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = taxAccount, Debit = 0m, Credit = taxAmount, Memo = memo + " · ضريبة" });
            // الذمم المدينة (طلب المالك ٢٤ ديسمبر): التذكرة الآجلة ترحّل متبقيها على 1100 في نفس القيد،
            // والتحصيل اللاحق (تصنيفه «تحصيل») يقفل 1100. لا يُطبَّق إلا على المستندات الجديدة، لا على الترحيل بأثر رجعي.
            if (m.TicketId is int tid && m.Direction == LedgerDirection.In
                && !(m.Category ?? string.Empty).Contains("تحصيل")
                && !(m.Category ?? string.Empty).Contains("سداد")
                && !(m.Category ?? string.Empty).Contains("تعديل"))
            {
                var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tid, ct);
                if (ticket is not null)
                {
                    var due = decimal.Round(ticket.Price - ticket.Discount + ticket.BagAmount - ticket.PaidAmount, 2);
                    if (due > 0.004m)
                    {
                        var arMemo = memo + " · متبقي على الراكب";
                        db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "1100", Debit = due, Credit = 0m, Memo = arMemo });
                        db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "4010", Debit = 0m, Credit = due, Memo = arMemo });
                    }
                }
            }
            await db.SaveChangesAsync(ct);
            done.Add(key);
            count++;
        }
        return count;
    }

    /// <summary>ترحيل كل حركة خزينة لم تُرحَّل بعد. يُرجع عدد ما رُحّل.</summary>
    public async Task<int> PostPendingAsync(Actor? actor, CancellationToken ct = default)
    {
        var movements = await _db.TreasuryTransactions.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
        if (movements.Count == 0) return 0;
        var posted = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == SourceType)
            .Select(e => e.SourceId).ToListAsync(ct);
        var done = posted.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // تخطي الحركات التي لها قيد مطابق أصلًا: إما مسجّلة في جدول التخطي (حركات مستوردة)،
        // أو مرجعها مطابق لمرجع قيد قائم غير مرحّل من الخزينة.
        var skipIds = new HashSet<int>();
        var skipRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var skips = await _db.Database.SqlQueryRaw<int>("SELECT TransactionId AS Value FROM TreasuryPostingSkips").ToListAsync(ct);
            foreach (var id in skips) skipIds.Add(id);
            var existingRefs = await _db.JournalEntries.AsNoTracking()
                .Where(e => e.SourceType != SourceType && e.Reference != "")
                .Select(e => e.Reference).ToListAsync(ct);
            foreach (var r in existingRefs) skipRefs.Add(r);
        }
        catch { /* الجدول يُنشأ عند أول تشغيل للمحاسبة؛ غيابه لا يوقف الترحيل */ }

        // قاعدة المالك ٢٤ ديسمبر: الدفتر ملاحق فقط — لا يُعدَّل قيد رُحِّل ولا يُحذف.
        // ما كان هنا من «ترقية» تنقل طرف القيود القديمة إلى حساب خزينة المكتب أُزيل، لأنها تعدّل قيودًا مرحَّلة.

        var count = 0;
        foreach (var m in movements)
        {
            var key = m.Id.ToString();
            if (done.Contains(key)) continue;
            if (skipIds.Contains(m.Id)) continue;
            if (!string.IsNullOrWhiteSpace(m.ReferenceNumber) && skipRefs.Contains(m.ReferenceNumber!)) continue;
            var (dr, cr, memo) = await MapAsync(_db, m, ct);
            if (dr is null || cr is null) continue;

            var entry = new JournalEntry
            {
                EntryDate = Fmt.ToCairo(m.OccurredAtUtc).ToString("yyyy-MM-dd"),
                CreatedAtUtc = _clock.UtcNow,
                Memo = memo,
                SourceType = SourceType,
                SourceId = key,
                OfficeId = m.OfficeId,
                CreatedBy = actor?.UserName ?? "النظام",
                Reference = $"JE-T{m.Id}"
            };
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync(ct);
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = dr, Debit = m.Amount, Credit = 0m, Memo = memo });
            _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = cr, Debit = 0m, Credit = m.Amount, Memo = memo });
            await _db.SaveChangesAsync(ct);
            done.Add(key);
            count++;
        }
        if (count > 0 && actor is not null)
        {
            _audit.Log(actor, "ترحيل حركات خزينة", "JournalEntry", "treasury",
                $"رُحّلت {count} حركة إلى اليومية (مفتاح منع الازدواج: {SourceType}+المعرّف)");
            await _db.SaveChangesAsync(ct);
        }
        return count;
    }

    /// <summary>
    /// مركز التكلفة (طلب المالك ٢٤ ديسمبر): الحافلة والخط من رحلة الحركة،
    /// فيُقرأ ربح كل حافلة وكل خط من القيود نفسها بلا حساب موازٍ.
    /// </summary>
    public static async Task<string?> CostCenterForAsync(Data.CodeBusDbContext db, TreasuryTransaction m, CancellationToken ct = default)
    {
        if (m.TripId is not int tripId) return null;
        return await CostCenterForTripAsync(db, tripId, ct);
    }

    /// <summary>مركز التكلفة من رقم الرحلة مباشرة (للقيود التي لا تُنشأ من حركة خزينة).</summary>
    public static async Task<string?> CostCenterForTripAsync(Data.CodeBusDbContext db, int tripId, CancellationToken ct = default)
    {
        var trip = await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return null;
        var bus = string.IsNullOrWhiteSpace(trip.BusNumber) ? null : "حافلة " + trip.BusNumber;
        var line = string.IsNullOrWhiteSpace(trip.LineName) ? null : trip.LineName;
        if (bus is null && line is null) return null;
        return bus is null ? line : line is null ? bus : bus + " · " + line;
    }


    /// <summary>حساب المصروف حسب تصنيفه (قرار المالك ٢٤ ديسمبر): وقود 5010 · صيانة 5020 · قطع غيار 5030 · إيجار 5040 · أجور 5050 · عام 5060.</summary>
    public static string? ExpenseAccountFor(string category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        var cat = category.Trim();
        if (cat.Contains("وقود") || cat.Contains("سولار") || cat.Contains("بنزين")) return "5010";
        if (cat.Contains("صيانة")) return "5020";
        if (cat.Contains("قطع")) return "5030";
        if (cat.Contains("إيجار") || cat.Contains("ايجار")) return "5040";
        if (cat.Contains("أجور") || cat.Contains("اجور") || cat.Contains("مرتب") || cat.Contains("رواتب")) return "5050";
        if (cat.Contains("عمول")) return "5060";
        if (cat.Contains("عام") || cat.Contains("إداري") || cat.Contains("اداري")) return "5060";
        return null;
    }

    /// <summary>تحديد طرفي القيد حسب نوع الحركة (القديمة: الحسابات 1010 نقدية · 1100 ذمم · 4010 إيراد تذاكر · 5070 مردودات ومصروفات).</summary>
    public static (string? Dr, string? Cr, string Memo) Map(TreasuryTransaction m, int? officeId)
    {
        var cat = (m.Category ?? string.Empty);
        // تسليم نقدية من موظف إلى خزينة فرعه: صفّان بنفس transferId يتقاصّان، فلا قيد لهما.
        if (cat.Contains("تسليم نقدية")) return (null, null, m.Description ?? cat);
        // تحويل عهدة بين موظفي المكتب نفسه: لا يخرج مال من المكتب ولا قيد له.
        if (cat.Contains("تحويل بين الموظفين")) return (null, null, m.Description ?? cat);
        var desc = string.IsNullOrWhiteSpace(m.Description) ? cat : m.Description!;
        // المحفظة الإلكترونية لها حسابها المستقل 1030؛ وما عداها نقدية الخزينة (1010 أو 1010-NN).
        // الحركات القديمة بلا طريقة (Method فارغ) تبقى على حساب النقدية كما رُحّلت من قبل.
        var isWallet = string.Equals((m.Method ?? string.Empty).Trim(), "wallet", StringComparison.OrdinalIgnoreCase);
        // التحصيل/الصرف البنكي (قرار المالك ٢٥ ديسمبر): الطرف النقدي هو البنك ١٠٢٠ لا خزنة المكتب.
        var isBank = string.Equals((m.Method ?? string.Empty).Trim(), "bank", StringComparison.OrdinalIgnoreCase);
        var cash = isBank
            ? AccountingService.BankAccount
            : isWallet
                ? AccountingService.WalletAccount
                : officeId is null ? AccountingService.CashAccount : AccountingService.OfficeCashCode(officeId.Value);
        if (m.Direction == LedgerDirection.In)
        {
            // رصيد افتتاحي لخزنة: ليس إيرادًا — دائن 3010 رأس المال (قرار المالك ٢٤ ديسمبر).
            if (cat.Contains("رصيد افتتاحي")) return (cash, "3010", desc);
            // «تحصيل» و«سداد متبقٍ» يقفلان الذمم 1100؛ البيع الجديد يذهب لإيراد 4010.
            var credit = (cat.Contains("تحصيل") || cat.Contains("سداد")) ? "1100" : "4010";
            // تعديل التذكرة: أي زيادة في المدفوع تسوية ذمة (1100) لا إيراد جديد.
            if (cat.Contains("تعديل")) credit = "1100";
            // الشحن له حساب إيراد مستقل 4020 (توحيد النسختين).
            else if (cat.Contains("شحن")) credit = "4020";
            return (cash, credit, desc);
        }
        // تخفيض المدفوع بالتعديل: الذمة تعود إلى 1100، والنقدية تخرج.
        if (cat.Contains("تعديل")) return ("1100", cash, desc);
        // ربط الحسابات (قرار المالك ٢٤ ديسمبر): كل تصنيف مصروف له حسابه، والمردودات وحدها على 5070.
        var expenseAccount = ExpenseAccountFor(cat);
        if (expenseAccount is not null) return (expenseAccount, cash, desc);
        return ("5070", cash, desc);
    }
}
