using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// سندات القبض والصرف (البند ٢٧): كل سند مستند مطبوع مرتبط بحركة خزينة واحدة على خزنة مختارة،
/// وقيده يُرحَّل تلقائيًا بقاعدة الترحيل القائمة — لا حساب يُختار من عندنا.
/// القبض: «تحصيل» يقفل الذمم 1100، و«إيراد» يذهب لإيراد 4010.
/// الصرف: تصنيف المصروف يحدد حسابه (وقود 5010 · صيانة 5020 · قطع 5030 · إيجار 5040 · أجور 5050 · عام 5060).
/// </summary>
public sealed class VoucherService
{
    public const string ReceiptCategory = "تحصيل";
    public const string IncomeCategory = "إيراد";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public VoucherService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record VoucherRow(int MovementId, string Reference, string Kind, DateTime OccurredAtUtc,
        decimal Amount, string Category, string Description, string? BoxName, int? OfficeId, string? Method,
        bool Reversed = false, bool IsReversal = false, string? ReversalReason = null);

    private async Task<List<CashBox>> BoxesAsync(Actor actor, CancellationToken ct)
    {
        var q = _db.CashBoxes.AsNoTracking().Where(b => b.IsActive);
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(b => b.OfficeId == oid);
        return OfficeOrdering.SortBoxes(await q.ToListAsync(ct), await _db.Offices.AsNoTracking().ToListAsync(ct));
    }

    public async Task<List<VoucherRow>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.ReferenceNumber.StartsWith("RCV-") || t.ReferenceNumber.StartsWith("PAY-"));
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(t => t.OfficeId == oid);
        var rows = await q.OrderByDescending(t => t.OccurredAtUtc).Take(200).ToListAsync(ct);
        var boxes = await BoxesAsync(actor, ct);
        var boxMap = boxes.ToDictionary(b => b.Id, b => b.Name);
        return rows.Select(t => new VoucherRow(t.Id, t.ReferenceNumber,
            t.ReferenceNumber.StartsWith("RCV-") ? "قبض" : "صرف", t.OccurredAtUtc, t.Amount, t.Category,
            t.Description, t.CashBoxId is int b && boxMap.TryGetValue(b, out var bn) ? bn : null, t.OfficeId, t.Method,
            Reversed: t.ReversedAtUtc is not null,
            IsReversal: t.ReversalOfTransactionId is not null,
            ReversalReason: t.ReversalReason)).ToList();
    }

    private async Task<(CashBox? box, OperationResult<TreasuryTransaction>? error)> BoxAsync(Actor actor, int cashBoxId, CancellationToken ct)
    {
        var box = await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == cashBoxId, ct);
        if (box is null || !box.IsActive)
            return (null, OperationResult<TreasuryTransaction>.Fail("اختر خزنة نشطة.", "bad_cash_box"));
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && box.OfficeId != oid)
            return (null, OperationResult<TreasuryTransaction>.Fail("الخزنة تتبع مكتبًا آخر.", "bad_cash_box"));
        return (box, null);
    }

    /// <summary>سند قبض: مبلغ يدخل خزنة مختارة، من طرف مسمّى، بصفته تحصيل ذمم أو إيراد.</summary>
    public async Task<OperationResult<TreasuryTransaction>> CreateReceiptAsync(Actor actor, int cashBoxId, decimal amount,
        string? party, string? reason, string? note, string? method, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<TreasuryTransaction>.Fail("سندات القبض من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<TreasuryTransaction>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var (box, error) = await BoxAsync(actor, cashBoxId, ct);
        if (box is null) return error!;
        var who = (party ?? string.Empty).Trim();
        if (who.Length < 2) return OperationResult<TreasuryTransaction>.Fail("اسم الطرف (الدافع) مطلوب.", "invalid_party");

        var kind = string.Equals((reason ?? string.Empty).Trim(), "إيراد", StringComparison.Ordinal) ? IncomeCategory : ReceiptCategory;
        var extra = string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}";
        var m = new TreasuryTransaction
        {
            OccurredAtUtc = _clock.UtcNow,
            Direction = LedgerDirection.In,
            Amount = decimal.Round(amount, 2),
            Category = kind,
            Description = $"سند قبض — {who}{extra} · {box.Name}",
            UserId = actor.UserId,
            ReferenceNumber = $"RCV-{Fmt.ToCairo(_clock.UtcNow):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
            OfficeId = box.OfficeId,
            CashBoxId = box.Id,
            Method = NormalizeMethod(method)
        };
        _db.TreasuryTransactions.Add(m);
        await _db.SaveChangesAsync(ct);   // القيد يُرحَّل تلقائيًا مع الحركة
        _audit.Log(actor, "سند قبض", "TreasuryTransaction", m.Id.ToString(),
            $"{m.ReferenceNumber} — {who} — {Fmt.Money(m.Amount)} على خزنة {box.Name}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<TreasuryTransaction>.Ok(m);
    }

    /// <summary>سند صرف: مبلغ يخرج من خزنة مختارة إلى طرف مسمّى تحت تصنيف مصروف قائم.</summary>
    public async Task<OperationResult<TreasuryTransaction>> CreatePaymentAsync(Actor actor, int cashBoxId, decimal amount,
        string? party, string? category, string? note, string? method, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<TreasuryTransaction>.Fail("سندات الصرف من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<TreasuryTransaction>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var (box, error) = await BoxAsync(actor, cashBoxId, ct);
        if (box is null) return error!;
        var who = (party ?? string.Empty).Trim();
        if (who.Length < 2) return OperationResult<TreasuryTransaction>.Fail("اسم الطرف (المستفيد) مطلوب.", "invalid_party");
        var cat = (category ?? "عام").Trim();
        if (Array.IndexOf(ExpenseService.Categories, cat) < 0) cat = "عام";

        var extra = string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}";
        var m = new TreasuryTransaction
        {
            OccurredAtUtc = _clock.UtcNow,
            Direction = LedgerDirection.Out,
            Amount = decimal.Round(amount, 2),
            Category = cat,
            Description = $"سند صرف — {who}{extra} · {box.Name}",
            UserId = actor.UserId,
            ReferenceNumber = $"PAY-{Fmt.ToCairo(_clock.UtcNow):yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
            OfficeId = box.OfficeId,
            CashBoxId = box.Id,
            Method = NormalizeMethod(method)
        };
        _db.TreasuryTransactions.Add(m);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "سند صرف", "TreasuryTransaction", m.Id.ToString(),
            $"{m.ReferenceNumber} — {who} — {Fmt.Money(m.Amount)} من خزنة {box.Name}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<TreasuryTransaction>.Ok(m);
    }

    public async Task<TreasuryTransaction?> GetAsync(Actor actor, int movementId, CancellationToken ct = default)
    {
        var m = await _db.TreasuryTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == movementId, ct);
        if (m is null) return null;
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && m.OfficeId != oid) return null;
        return m;
    }

    private static string? NormalizeMethod(string? method) => (method ?? string.Empty).Trim() switch
    {
        "wallet" or "محفظة" => "wallet",
        "insta" or "إنستاباي" => "insta",
        "sub" or "اشتراك" => "sub",
        _ => "cash"
    };
}
