using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>المصروفات: تسجيل مصروف بمبلغه كحركة خزينة خارج، مع تقرير إجماليات بالبند.</summary>
public sealed class ExpenseService
{
    public static readonly string[] Categories = { "وقود", "صيانة", "قطع غيار", "أجور", "تراخيص", "عام" };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AccountingService? _accounting;

    public ExpenseService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService? accounting = null)
    {
        _db = db; _clock = clock; _audit = audit; _accounting = accounting;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Expenses (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  OfficeId INTEGER NOT NULL,
  Category TEXT NOT NULL DEFAULT 'عام',
  Amount TEXT NOT NULL DEFAULT '0',
  OccurredAtUtc TEXT NOT NULL,
  BusId INTEGER NULL,
  TripId INTEGER NULL,
  Note TEXT NULL,
  ReferenceNumber TEXT NOT NULL DEFAULT '',
  UserId INTEGER NOT NULL DEFAULT 0,
  TreasuryTransactionId INTEGER NOT NULL DEFAULT 0);", ct);

    public async Task EnsureReversalColumnsAsync(CancellationToken ct = default)
    {
        foreach (var sql in new[]
                 {
                     "ALTER TABLE Expenses ADD COLUMN ReversedAtUtc TEXT NULL;",
                     "ALTER TABLE Expenses ADD COLUMN ReversalReason TEXT NULL;"
                 })
        {
            try { await _db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* العمود موجود */ }
        }
    }

    public async Task<OperationResult<Expense>> AddAsync(
        Actor actor, int? officeId, string? category, decimal amount, string? note, int? busId = null,
        CancellationToken ct = default)
        => await AddAsync(actor, officeId, category, amount, note, busId, null, ct);

    /// <summary>مصروف مدفوع من خزنة بعينها داخل المكتب (طلب المالك ٢٤ ديسمبر).</summary>
    public async Task<OperationResult<Expense>> AddAsync(
        Actor actor, int? officeId, string? category, decimal amount, string? note, int? busId, int? cashBoxId,
        CancellationToken ct = default)
        => await AddAsync(actor, officeId, category, amount, note, busId, cashBoxId, null, null, ct);

    /// <summary>
    /// مصروف بأبعاده الثلاثة (الدفعة ب، أمر المالك ٢٨ ديسمبر): الحافلة والسائق والورشة.
    /// الأبعاد اختيارية ولا تُفرض على المصروفات القديمة؛ تُستخدم في تقارير التكلفة ومقارنة الورش.
    /// </summary>
    public async Task<OperationResult<Expense>> AddAsync(
        Actor actor, int? officeId, string? category, decimal amount, string? note, int? busId, int? cashBoxId,
        int? driverId, string? workshop, CancellationToken ct = default)
        => await AddAsync(actor, officeId, category, amount, note, busId, cashBoxId, driverId, workshop, null, ct);

    /// <summary>
    /// مصروف مربوط بالرحلة (أمر المالك ٣٠ ديسمبر): المصروف يُنسب إلى رحلة بعينها فيدخل مكسبها،
    /// وإلى حافلتها عبر الرحلة في تقرير الحافلات. الربط اختياري ولا يُفرض على المصروفات القديمة.
    /// </summary>
    public async Task<OperationResult<Expense>> AddAsync(
        Actor actor, int? officeId, string? category, decimal amount, string? note, int? busId, int? cashBoxId,
        int? driverId, string? workshop, int? tripId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Expense>.Fail("تسجيل المصروف من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<Expense>.Fail("مبلغ المصروف يجب أن يكون أكبر من صفر.", "invalid_amount");

        int targetOffice;
        if (actor.SeesAllOffices)
        {
            if (officeId is null) return OperationResult<Expense>.Fail("اختر المكتب.", "office_required");
            targetOffice = officeId.Value;
        }
        else
        {
            if (actor.OfficeId is null) return OperationResult<Expense>.Fail("حسابك غير مرتبط بمكتب.", "no_office");
            targetOffice = actor.OfficeId.Value;
        }
        if (!await _db.Offices.AnyAsync(o => o.Id == targetOffice, ct))
            return OperationResult<Expense>.Fail("المكتب غير موجود.", "office_not_found");

        var cat = (category ?? "عام").Trim();
        if (Array.IndexOf(Categories, cat) < 0) cat = "عام";
        var n = (note ?? string.Empty).Trim();
        if (n.Length < 3) return OperationResult<Expense>.Fail("بيان المصروف مطلوب.", "invalid_note");

        var now = _clock.UtcNow;
        if (_accounting is not null && await _accounting.IsLockedAsync(now, ct))
            return OperationResult<Expense>.Fail("الفترة المحاسبية مقفولة. افتحها أولًا.", "period_locked");

        CashBox? box = null;
        if (cashBoxId is int boxId && boxId > 0)
        {
            box = await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == boxId, ct);
            if (box is null || !box.IsActive) return OperationResult<Expense>.Fail("الخزنة غير متاحة.", "bad_cash_box");
            if (box.OfficeId != targetOffice) return OperationResult<Expense>.Fail("الخزنة تتبع مكتبًا آخر.", "bad_cash_box");
        }

        // الرحلة المختارة تُتحقَّق قبل أي كتابة: موجودة، وفي مكتب المصروف نفسه.
        Trip? trip = null;
        if (tripId is int tid && tid > 0)
        {
            trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tid, ct);
            if (trip is null) return OperationResult<Expense>.Fail("الرحلة غير موجودة.", "trip_not_found");
            if (trip.OfficeId != targetOffice) return OperationResult<Expense>.Fail("الرحلة تتبع مكتبًا آخر.", "trip_other_office");
            // حافلة الرحلة تُعتمد إن لم تُختر حافلة، فلا يبقى المصروف بلا حافلة في تقريرها.
            if (busId is null && trip.BusId is not null) busId = trip.BusId;
        }

        var reference = $"EXP-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var value = decimal.Round(amount, 2);

        var movement = new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.Out,
            Amount = value,
            Category = $"مصروف {cat}",
            Description = box is null ? n : $"{n} · {box.Name}",
            UserId = actor.UserId,
            ReferenceNumber = reference,
            OfficeId = targetOffice,
            CashBoxId = box?.Id
        };
        _db.TreasuryTransactions.Add(movement);
        await _db.SaveChangesAsync(ct);

        var expense = new Expense
        {
            OfficeId = targetOffice, Category = cat, Amount = value, OccurredAtUtc = now,
            BusId = busId, Note = n, ReferenceNumber = reference, UserId = actor.UserId,
            DriverId = driverId,
            Workshop = string.IsNullOrWhiteSpace(workshop) ? null : workshop!.Trim(),
            TripId = tripId is int linkTrip && linkTrip > 0 ? linkTrip : null,
            TreasuryTransactionId = movement.Id
        };
        _db.Expenses.Add(expense);
        await _db.SaveChangesAsync(ct);

        var dims = new List<string>();
        if (busId is int bid) dims.Add("حافلة #" + bid);
        if (driverId is int did) dims.Add("سائق #" + did);
        if (!string.IsNullOrWhiteSpace(workshop)) dims.Add("ورشة " + workshop!.Trim());
        if (trip is not null) dims.Add("رحلة " + trip.Code);
        _audit.Log(actor, "تسجيل مصروف", "Expense", expense.Id.ToString(),
            $"{cat} — {Fmt.Money(value)} — {n}" + (dims.Count > 0 ? " · " + string.Join(" · ", dims) : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult<Expense>.Ok(expense);
    }

    /// <summary>
    /// إلغاء مصروف: يُعكس حركة خزينته بقيد عكسي بسبب مكتوب، ويُعلَّم المصروف «ملغى» فيخرج من الإجماليات.
    /// لا يُحذف صف ولا مبلغ.
    /// </summary>
    public async Task<OperationResult> ReverseAsync(Actor actor, int expenseId, string? reason, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        await EnsureReversalColumnsAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("إلغاء المصروف من صلاحية المالك أو المحاسب.", "forbidden");

        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3) return OperationResult.Fail("سبب الإلغاء مطلوب مكتوبًا (٣ أحرف على الأقل).", "reason_required");

        var expense = await _db.Expenses.FirstOrDefaultAsync(e => e.Id == expenseId, ct);
        if (expense is null) return OperationResult.Fail("المصروف غير موجود.", "not_found");
        if (!actor.SeesAllOffices && expense.OfficeId != actor.OfficeId)
            return OperationResult.Fail("هذا المصروف ليس في مكتبك.", "forbidden");
        if (expense.ReversedAtUtc is not null) return OperationResult.Fail("هذا المصروف ملغى بالفعل.", "already_reversed");

        var treasury = new TreasuryService(_db, _clock, _audit, _accounting);
        var reversed = await treasury.ReverseAsync(actor, expense.TreasuryTransactionId, why, ct);
        if (!reversed.Succeeded) return OperationResult.Fail(reversed.Error, reversed.Code);

        expense.ReversedAtUtc = _clock.UtcNow;
        expense.ReversalReason = why;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إلغاء مصروف", "Expense", expense.Id.ToString(), $"{expense.Category} — {Fmt.Money(expense.Amount)} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<IReadOnlyList<Expense>> RecentAsync(int take = 200, int? officeId = null, string? category = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        await EnsureReversalColumnsAsync(ct);
        var q = _db.Expenses.AsNoTracking().AsQueryable();
        if (officeId is not null) q = q.Where(e => e.OfficeId == officeId);
        if (!string.IsNullOrWhiteSpace(category)) q = q.Where(e => e.Category == category);
        return await q.OrderByDescending(e => e.Id).Take(take).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<(string Category, decimal Total, int Count)>> ByCategoryAsync(int? officeId, CancellationToken ct = default)
    {
        var rows = (await RecentAsync(2000, officeId, null, ct)).Where(r => r.ReversedAtUtc is null).ToList();
        return rows.GroupBy(r => r.Category)
            .Select(g => (g.Key, g.Sum(x => x.Amount), g.Count()))
            .OrderByDescending(x => x.Item2)
            .ToList();
    }
}
