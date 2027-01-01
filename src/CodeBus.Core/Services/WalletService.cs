using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// محفظة رصيد الراكب (طلب المالك ٢٦ ديسمبر): شحن نقدي في المكتب يُعتمد فورًا،
/// وشحن تحويل (إنستاباي/محفظة) يبقى معلّقًا حتى يعتمده المحاسب. الرصيد يُحسب من الحركات
/// المعتمدة فقط — لا يُخزَّن رقم قابل للانحراف. كل حركة تُسجَّل في سجل التغيير.
/// </summary>
public sealed class WalletService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public WalletService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    { _db = db; _audit = audit; _clock = clock; }

    /// <summary>رقم الهاتف المطبَّع: أرقام فقط، والبادئة 0 تُحوَّل إلى 20 (مصر).</summary>
    public static string NormalizePhone(string? raw)
    {
        var d = new string((raw ?? string.Empty).Where(char.IsDigit).ToArray());
        if (d.Length == 0) return string.Empty;
        if (d.StartsWith("0", StringComparison.Ordinal)) return "20" + d[1..];
        if (d.Length == 10 && d.StartsWith("1", StringComparison.Ordinal)) return "20" + d;
        return d;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PassengerWallets (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Phone TEXT NOT NULL,
  PassengerName TEXT NOT NULL DEFAULT '',
  CustomerId INTEGER NULL,
  CreatedAtUtc TEXT NOT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1);", ct);
        try { await _db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_PassengerWallets_Phone ON PassengerWallets(Phone);", ct); } catch { }
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS WalletTransactions (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  WalletId INTEGER NOT NULL,
  Direction INTEGER NOT NULL,
  Method INTEGER NOT NULL,
  Status INTEGER NOT NULL,
  Amount TEXT NOT NULL DEFAULT '0',
  Reference TEXT NULL,
  Note TEXT NULL,
  TicketId INTEGER NULL,
  OfficeId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  DecidedAtUtc TEXT NULL,
  DecidedByUserId INTEGER NULL,
  DecisionNote TEXT NULL);", ct);
        try { await _db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_WalletTransactions_Wallet ON WalletTransactions(WalletId, Status);", ct); } catch { }
    }

    public async Task<PassengerWallet?> FindAsync(string? phone, CancellationToken ct = default)
    {
        var key = NormalizePhone(phone);
        if (key.Length < 8) return null;
        return await _db.PassengerWallets.AsNoTracking().FirstOrDefaultAsync(w => w.Phone == key, ct);
    }

    public async Task<PassengerWallet> GetOrCreateAsync(string phone, string? name, CancellationToken ct = default)
    {
        var key = NormalizePhone(phone);
        var wallet = await _db.PassengerWallets.FirstOrDefaultAsync(w => w.Phone == key, ct);
        if (wallet is null)
        {
            wallet = new PassengerWallet { Phone = key, PassengerName = (name ?? string.Empty).Trim(), CreatedAtUtc = _clock.UtcNow };
            _db.PassengerWallets.Add(wallet);
            await _db.SaveChangesAsync(ct);
        }
        else if (!string.IsNullOrWhiteSpace(name) && wallet.PassengerName != name!.Trim())
        {
            wallet.PassengerName = name.Trim();
            await _db.SaveChangesAsync(ct);
        }
        return wallet;
    }

    /// <summary>الرصيد = مجموع الدائن المعتمد − مجموع المدين المعتمد. المعلّق لا يمسّ الرصيد.</summary>
    public async Task<decimal> BalanceAsync(int walletId, CancellationToken ct = default)
    {
        var rows = await _db.WalletTransactions.AsNoTracking()
            .Where(t => t.WalletId == walletId && t.Status == WalletStatus.Approved)
            .Select(t => new { t.Direction, t.Amount }).ToListAsync(ct);
        var credit = rows.Where(r => r.Direction == WalletDirection.Credit).Sum(r => r.Amount);
        var debit = rows.Where(r => r.Direction == WalletDirection.Debit).Sum(r => r.Amount);
        return decimal.Round(credit - debit, 2);
    }

    public async Task<IReadOnlyList<WalletTransaction>> HistoryAsync(int walletId, CancellationToken ct = default) =>
        await _db.WalletTransactions.AsNoTracking().Where(t => t.WalletId == walletId)
            .OrderByDescending(t => t.Id).Take(200).ToListAsync(ct);

    /// <summary>
    /// شحن رصيد: النقدي في المكتب يُعتمد فورًا، والتحويل يبقى معلّقًا حتى يعتمده المحاسب.
    /// التحويل بلا رقم عملية يُرفض — لا اعتماد على كلام.
    /// </summary>
    public async Task<OperationResult<WalletTransaction>> TopUpAsync(Actor actor, string phone, string? name, decimal amount,
        WalletMethod method, string? reference, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (amount <= 0) return OperationResult<WalletTransaction>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "amount_invalid");
        if (method is not (WalletMethod.Cash or WalletMethod.InstaPay or WalletMethod.EWallet))
            return OperationResult<WalletTransaction>.Fail("طريقة الشحن نقدي أو إنستاباي أو محفظة إلكترونية.", "method_invalid");
        var key = NormalizePhone(phone);
        if (key.Length < 8) return OperationResult<WalletTransaction>.Fail("رقم هاتف الراكب غير صالح.", "phone_invalid");
        if (method != WalletMethod.Cash && string.IsNullOrWhiteSpace(reference))
            return OperationResult<WalletTransaction>.Fail("شحن التحويل يحتاج رقم العملية.", "reference_required");

        var wallet = await GetOrCreateAsync(key, name, ct);
        var cash = method == WalletMethod.Cash;
        var tx = new WalletTransaction
        {
            WalletId = wallet.Id,
            Direction = WalletDirection.Credit,
            Method = method,
            Status = cash ? WalletStatus.Approved : WalletStatus.Pending,
            Amount = decimal.Round(amount, 2),
            Reference = string.IsNullOrWhiteSpace(reference) ? null : reference!.Trim(),
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            OfficeId = actor.OfficeId ?? 0,
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId,
            DecidedAtUtc = cash ? _clock.UtcNow : null,
            DecidedByUserId = cash ? actor.UserId : null
        };
        _db.WalletTransactions.Add(tx);
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, cash ? "شحن محفظة نقدًا" : "طلب شحن محفظة بتحويل", "Wallet", tx.Id.ToString(),
            $"راكب {wallet.PassengerName} ({wallet.Phone}) · {Fmt.Money(tx.Amount)} · {MethodName(method)}"
            + (tx.Reference is null ? "" : $" · عملية {tx.Reference}") + (cash ? "" : " · معلّق حتى اعتماد المحاسب"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<WalletTransaction>.Ok(tx);
    }

    /// <summary>اعتماد المحاسب لشحن تحويل: يدخل الرصيد الآن، ويُكتب سطر تدقيق باسمه ووقته.</summary>
    public async Task<OperationResult<WalletTransaction>> ApproveAsync(Actor actor, int transactionId, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<WalletTransaction>.Fail("اعتماد الشحن من صلاحية المحاسب أو المالك.", "forbidden");
        var tx = await _db.WalletTransactions.FirstOrDefaultAsync(t => t.Id == transactionId, ct);
        if (tx is null) return OperationResult<WalletTransaction>.Fail("الحركة غير موجودة.", "not_found");
        if (tx.Status != WalletStatus.Pending)
            return OperationResult<WalletTransaction>.Fail("هذه الحركة لم تعد معلّقة.", "not_pending");

        tx.Status = WalletStatus.Approved;
        tx.DecidedAtUtc = _clock.UtcNow;
        tx.DecidedByUserId = actor.UserId;
        tx.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);

        var wallet = await _db.PassengerWallets.AsNoTracking().FirstAsync(w => w.Id == tx.WalletId, ct);
        _audit.Log(actor, "اعتماد شحن محفظة", "Wallet", tx.Id.ToString(),
            $"راكب {wallet.PassengerName} ({wallet.Phone}) · {Fmt.Money(tx.Amount)} · {MethodName(tx.Method)}"
            + (tx.Reference is null ? "" : $" · عملية {tx.Reference}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<WalletTransaction>.Ok(tx);
    }

    /// <summary>رفض شحن تحويل: لا يمسّ الرصيد، ويُكتب في السجل بسبب الرفض.</summary>
    public async Task<OperationResult<WalletTransaction>> RejectAsync(Actor actor, int transactionId, string? reason, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<WalletTransaction>.Fail("رفض الشحن من صلاحية المحاسب أو المالك.", "forbidden");
        var tx = await _db.WalletTransactions.FirstOrDefaultAsync(t => t.Id == transactionId, ct);
        if (tx is null) return OperationResult<WalletTransaction>.Fail("الحركة غير موجودة.", "not_found");
        if (tx.Status != WalletStatus.Pending)
            return OperationResult<WalletTransaction>.Fail("هذه الحركة لم تعد معلّقة.", "not_pending");
        if (string.IsNullOrWhiteSpace(reason))
            return OperationResult<WalletTransaction>.Fail("سبب الرفض مطلوب.", "reason_required");

        tx.Status = WalletStatus.Rejected;
        tx.DecidedAtUtc = _clock.UtcNow;
        tx.DecidedByUserId = actor.UserId;
        tx.DecisionNote = reason!.Trim();
        await _db.SaveChangesAsync(ct);

        var wallet = await _db.PassengerWallets.AsNoTracking().FirstAsync(w => w.Id == tx.WalletId, ct);
        _audit.Log(actor, "رفض شحن محفظة", "Wallet", tx.Id.ToString(),
            $"راكب {wallet.PassengerName} ({wallet.Phone}) · {Fmt.Money(tx.Amount)} · السبب: {reason!.Trim()}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<WalletTransaction>.Ok(tx);
    }

    /// <summary>خصم من الرصيد عند الحجز — لا يزيد على المتاح، ويُسجَّل في سجل التغيير.</summary>
    public async Task<OperationResult<WalletTransaction>> PayAsync(Actor actor, string phone, decimal amount, int? ticketId,
        string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (amount <= 0) return OperationResult<WalletTransaction>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "amount_invalid");
        var wallet = await FindAsync(phone, ct);
        if (wallet is null) return OperationResult<WalletTransaction>.Fail("لا توجد محفظة لهذا الرقم.", "wallet_missing");
        var balance = await BalanceAsync(wallet.Id, ct);
        if (amount > balance)
            return OperationResult<WalletTransaction>.Fail($"الرصيد المتاح {Fmt.Money(balance)} لا يكفي لخصم {Fmt.Money(amount)}.", "insufficient");

        var tx = new WalletTransaction
        {
            WalletId = wallet.Id, Direction = WalletDirection.Debit, Method = WalletMethod.Balance,
            Status = WalletStatus.Approved, Amount = decimal.Round(amount, 2), TicketId = ticketId,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(), OfficeId = actor.OfficeId ?? 0,
            CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId,
            DecidedAtUtc = _clock.UtcNow, DecidedByUserId = actor.UserId
        };
        _db.WalletTransactions.Add(tx);
        await _db.SaveChangesAsync(ct);

        // قيد يومية بلا أي حركة نقدية (قرار main ٢٦ ديسمبر): من «أرصدة محافظ الركاب» إلى «إيراد تذاكر».
        var entry = new JournalEntry
        {
            EntryDate = Fmt.ToCairo(tx.CreatedAtUtc).ToString("yyyy-MM-dd"),
            CreatedAtUtc = _clock.UtcNow,
            Memo = $"دفع من محفظة الراكب {wallet.PassengerName}" + (ticketId is null ? "" : $" · تذكرة {ticketId}"),
            SourceType = "wallet",
            SourceId = tx.Id.ToString(),
            OfficeId = tx.OfficeId == 0 ? null : tx.OfficeId,
            CreatedBy = actor.UserName,
            Reference = $"JE-W{tx.Id}"
        };
        _db.JournalEntries.Add(entry);
        await _db.SaveChangesAsync(ct);
        _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "2060", Debit = tx.Amount, Credit = 0m, Memo = entry.Memo });
        _db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "4010", Debit = 0m, Credit = tx.Amount, Memo = entry.Memo });
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "خصم من محفظة الراكب", "Wallet", tx.Id.ToString(),
            $"راكب {wallet.PassengerName} ({wallet.Phone}) · {Fmt.Money(tx.Amount)}" + (ticketId is null ? "" : $" · تذكرة {ticketId}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<WalletTransaction>.Ok(tx);
    }

    public async Task<IReadOnlyList<WalletTransaction>> PendingAsync(CancellationToken ct = default) =>
        await _db.WalletTransactions.AsNoTracking().Where(t => t.Status == WalletStatus.Pending)
            .OrderBy(t => t.Id).ToListAsync(ct);

    public static string MethodName(WalletMethod m) => m switch
    {
        WalletMethod.Cash => "نقدًا في المكتب",
        WalletMethod.InstaPay => "تحويل إنستاباي",
        WalletMethod.EWallet => "محفظة إلكترونية",
        WalletMethod.Balance => "رصيد المحفظة",
        _ => "تسوية"
    };
}
