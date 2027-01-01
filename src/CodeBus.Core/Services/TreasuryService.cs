using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الخزينة. لكل مكتب خزينته، والمالك والمدير يريان الإجمالي أو خزينة مكتب بعينه.
/// الرصيد = مجموع الداخل ناقص الخارج، محسوبًا من الحركات نفسها.
/// </summary>
public class TreasuryService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly UserNotificationService? _notifications;
    private readonly AccountingService? _accounting;

    /// <summary>قفل اليوم بعد التقفيل (الفكرة ٤). اختياري حتى لا تتأثر الاختبارات القائمة.</summary>
    private readonly DayLockService? _dayLocks;

    public TreasuryService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService? accounting = null,
        UserNotificationService? notifications = null, DayLockService? dayLocks = null)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _notifications = notifications;
        _accounting = accounting;
        _dayLocks = dayLocks;
    }

    /// <summary>هل التاريخ داخل فترة مقفولة؟ القفل يمنع أي حركة مالية جديدة عليه.</summary>
    private async Task<bool> LockedAsync(DateTime at, CancellationToken ct)
        => _accounting is not null && await _accounting.IsLockedAsync(at, ct);

    public async Task<TreasurySummary> SummaryAsync(int? officeId = null, CancellationToken ct = default)
    {
        var query = _db.TreasuryTransactions.AsNoTracking().AsQueryable();
        if (officeId is not null) query = query.Where(t => t.OfficeId == officeId);

        var rows = await query.Select(t => new { t.Direction, t.Amount, t.OccurredAtUtc }).ToListAsync(ct);

        var todayStart = Fmt.FromCairo(Fmt.ToCairo(_clock.UtcNow).Date);
        var todayEnd = todayStart.AddDays(1);

        return new TreasurySummary
        {
            TotalIn = rows.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount),
            TotalOut = rows.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount),
            TodayIn = rows.Where(r => r.Direction == LedgerDirection.In && r.OccurredAtUtc >= todayStart && r.OccurredAtUtc < todayEnd).Sum(r => r.Amount),
            TodayOut = rows.Where(r => r.Direction == LedgerDirection.Out && r.OccurredAtUtc >= todayStart && r.OccurredAtUtc < todayEnd).Sum(r => r.Amount),
            Count = rows.Count
        };
    }

    public async Task<decimal> BalanceAsync(int? officeId = null, CancellationToken ct = default)
        => (await SummaryAsync(officeId, ct)).Balance;

    public async Task<IReadOnlyList<TreasuryTransaction>> RecentAsync(int take = 200, int? officeId = null, CancellationToken ct = default)
    {
        var query = _db.TreasuryTransactions.AsNoTracking().AsQueryable();
        if (officeId is not null) query = query.Where(t => t.OfficeId == officeId);
        return await query.OrderByDescending(t => t.Id).Take(take).ToListAsync(ct);
    }

    /// <summary>أرصدة كل مكتب في سطر واحد، للمالك والمدير.</summary>
    public async Task<IReadOnlyList<(Office Office, TreasurySummary Summary)>> ByOfficeAsync(CancellationToken ct = default)
    {
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        var rows = await _db.TreasuryTransactions.AsNoTracking()
            .Select(t => new { t.OfficeId, t.Direction, t.Amount })
            .ToListAsync(ct);

        return offices.Select(o =>
        {
            var mine = rows.Where(r => r.OfficeId == o.Id).ToList();
            return (o, new TreasurySummary
            {
                TotalIn = mine.Where(r => r.Direction == LedgerDirection.In).Sum(r => r.Amount),
                TotalOut = mine.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount),
                Count = mine.Count
            });
        }).ToList();
    }

    /// <summary>تحويل بين خزينتين: حركة خارج من المكتب المصدر وداخلة إلى المكتب المستلم بنفس الرقم المرجعي.</summary>
    public Task<OperationResult> TransferAsync(Actor actor, int fromOfficeId, int toOfficeId, decimal amount, string? description, CancellationToken ct = default)
        => TransferAsync(actor, fromOfficeId, toOfficeId, amount, 0m, 0m, description, ct);

    /// <summary>تحويل بين الخزائن بثلاث خانات (نقدي/محفظة/إنستاباي) — صفّ لكل طريقة على الخزنتين.</summary>
    public async Task<OperationResult> TransferAsync(Actor actor, int fromOfficeId, int toOfficeId, decimal cash, decimal wallet, decimal insta, string? description, CancellationToken ct = default)
    {
        var amount = decimal.Round(cash + wallet + insta, 2);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult.Fail("التحويل بين الخزائن من صلاحية المالك أو المحاسب فقط.", "forbidden");
        if (!actor.SeesAllOffices)
            return OperationResult.Fail("التحويل بين الخزائن يحتاج حسابًا يرى كل المكاتب.", "forbidden");
        if (amount <= 0) return OperationResult.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        if (fromOfficeId == toOfficeId) return OperationResult.Fail("لا يمكن التحويل إلى نفس المكتب.", "same_office");

        var from = await _db.Offices.FirstOrDefaultAsync(o => o.Id == fromOfficeId, ct);
        var to = await _db.Offices.FirstOrDefaultAsync(o => o.Id == toOfficeId, ct);
        if (from is null || to is null) return OperationResult.Fail("أحد المكتبين غير موجود.", "office_not_found");

        if (await LockedAsync(_clock.UtcNow, ct))
            return OperationResult.Fail("الفترة المحاسبية مقفولة. افتحها من شاشة المحاسبة أولًا.", "period_locked");

        var value = decimal.Round(amount, 2);
        var reference = $"TR-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var note = string.IsNullOrWhiteSpace(description) ? "تحويل بين الخزائن" : description!.Trim();
        var now = _clock.UtcNow;

        var parts = new List<(decimal Value, string Method, string Label)>
        {
            (decimal.Round(cash, 2), "cash", "نقدي"),
            (decimal.Round(wallet, 2), "wallet", "محفظة إلكترونية"),
            (decimal.Round(insta, 2), "insta", "إنستاباي")
        }.Where(x => x.Value > 0).ToList();
        if (parts.Count == 0) return OperationResult.Fail("أدخل مبلغًا في خانة واحدة على الأقل.", "invalid_amount");
        foreach (var part in parts)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now, Direction = LedgerDirection.Out, Amount = part.Value, Method = part.Method,
                Category = "تحويل بين الخزائن",
                Description = $"{note} — إلى {to.Name} · {part.Label}", UserId = actor.UserId, ReferenceNumber = reference, OfficeId = from.Id
            });
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now, Direction = LedgerDirection.In, Amount = part.Value, Method = part.Method,
                Category = "تحويل بين الخزائن",
                Description = $"{note} — من {from.Name} · {part.Label}", UserId = actor.UserId, ReferenceNumber = reference, OfficeId = to.Id
            });
        }

        _audit.Log(actor, "تحويل بين الخزائن", "Treasury", reference, $"{Fmt.Money(value)} من {from.Name} إلى {to.Name}");

        // إشعار استلام لكل طرف (طلب المالك ٢٤ ديسمبر): سطر واضح، لا شارة عدد.
        if (_notifications is null) { await _db.SaveChangesAsync(ct); return OperationResult.Ok(); }
        var when = Fmt.DateTime12(now);
        var parties = await _db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.OfficeId == from.Id || u.OfficeId == to.Id))
            .Select(u => new { u.Id, u.OfficeId })
            .ToListAsync(ct);
        foreach (var party in parties)
        {
            var isReceiver = party.OfficeId == to.Id;
            await _notifications.AddAsync(party.Id, "transfer",
                isReceiver ? "استلمت تحويلًا" : "سلّمت تحويلًا",
                isReceiver
                    ? $"استلمت في خزنة {to.Name} مبلغ {Fmt.Money(value)} من خزنة {from.Name} في {when} — إثبات {reference}"
                    : $"سلّمت من خزنة {from.Name} مبلغ {Fmt.Money(value)} إلى خزنة {to.Name} في {when} — إثبات {reference}",
                "treasury", reference, ct);
        }
        if (!parties.Any(x => x.Id == actor.UserId))
            await _notifications.AddAsync(actor.UserId, "transfer", "تحويل بين الخزائن",
                $"حوّلت {Fmt.Money(value)} من خزنة {from.Name} إلى خزنة {to.Name} في {when} — إثبات {reference}",
                "treasury", reference, ct);

        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>حركة يدوية بمبلغ واحد (قديمًا).</summary>
    public Task<OperationResult<TreasuryTransaction>> AddManualEntryAsync(
        Actor actor, LedgerDirection direction, decimal amount, string category, string description,
        int? officeId = null, CancellationToken ct = default)
        => AddManualEntryCoreAsync(actor, direction, amount, 0m, 0m, 0m, category, description, officeId, null, ct);

    /// <summary>حركة يدوية بثلاث خانات مبالغ (نقدي · محفظة · إنستاباي) — طلب المالك ٢٤ ديسمبر.</summary>
    public Task<OperationResult<TreasuryTransaction>> AddManualEntryAsync(
        Actor actor, LedgerDirection direction, decimal cash, decimal wallet, decimal insta, string category, string description,
        int? officeId = null, CancellationToken ct = default)
        => AddManualEntryCoreAsync(actor, direction, 0m, cash, wallet, insta, category, description, officeId, null, ct);

    /// <summary>حركة يدوية على خزنة بعينها (طلب المالك ٢٤ ديسمبر: خزائن متعددة).</summary>
    public Task<OperationResult<TreasuryTransaction>> AddManualEntryAsync(
        Actor actor, LedgerDirection direction, decimal cash, decimal wallet, decimal insta, string category, string description,
        int? officeId, int? cashBoxId, CancellationToken ct = default)
        => AddManualEntryCoreAsync(actor, direction, 0m, cash, wallet, insta, category, description, officeId, cashBoxId, ct);

    private async Task<OperationResult<TreasuryTransaction>> AddManualEntryCoreAsync(
        Actor actor, LedgerDirection direction, decimal amount, decimal cash, decimal wallet, decimal insta,
        string category, string description, int? officeId, int? cashBoxId, CancellationToken ct)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<TreasuryTransaction>.Fail("إضافة حركة خزينة يدوية من صلاحية المالك أو المحاسب فقط.", "forbidden");
        if (cash < 0 || wallet < 0 || insta < 0 || amount < 0)
            return OperationResult<TreasuryTransaction>.Fail("لا مبالغ سالبة.", "invalid_amount");
        var splitTotal = decimal.Round(cash + wallet + insta, 2);
        if (splitTotal > 0) amount = splitTotal;
        if (amount <= 0) return OperationResult<TreasuryTransaction>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var cat = (category ?? string.Empty).Trim();
        if (cat.Length < 2) return OperationResult<TreasuryTransaction>.Fail("نوع الحركة مطلوب.", "invalid_category");
        var desc = (description ?? string.Empty).Trim();
        if (desc.Length < 2) return OperationResult<TreasuryTransaction>.Fail("بيان الحركة مطلوب.", "invalid_description");

        int targetOffice;
        if (actor.SeesAllOffices)
        {
            if (officeId is null) return OperationResult<TreasuryTransaction>.Fail("اختر المكتب.", "office_required");
            targetOffice = officeId.Value;
        }
        else
        {
            if (actor.OfficeId is null) return OperationResult<TreasuryTransaction>.Fail("حسابك غير مرتبط بمكتب. راجع المالك.", "no_office");
            targetOffice = actor.OfficeId.Value;
        }
        if (!await _db.Offices.AnyAsync(o => o.Id == targetOffice, ct))
            return OperationResult<TreasuryTransaction>.Fail("المكتب غير موجود.", "office_not_found");

        // الخزنة داخل المكتب (اختيارية): إن اختارها المستخدم وجب أن تكون تابعة للمكتب ونشطة.
        CashBox? box = null;
        if (cashBoxId is int boxId && boxId > 0)
        {
            box = await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == boxId, ct);
            if (box is null || !box.IsActive) return OperationResult<TreasuryTransaction>.Fail("الخزنة غير متاحة.", "bad_cash_box");
            if (box.OfficeId != targetOffice) return OperationResult<TreasuryTransaction>.Fail("الخزنة تتبع مكتبًا آخر.", "bad_cash_box");
        }

        if (await LockedAsync(_clock.UtcNow, ct))
            return OperationResult<TreasuryTransaction>.Fail("الفترة المحاسبية مقفولة. افتحها من شاشة المحاسبة أولًا.", "period_locked");

        var reference = $"M-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var parts = splitTotal > 0
            ? new List<(decimal Value, string Method, string Label)>
              {
                  (decimal.Round(cash, 2), "cash", "نقدي"),
                  (decimal.Round(wallet, 2), "wallet", "محفظة إلكترونية"),
                  (decimal.Round(insta, 2), "insta", "إنستاباي")
              }.Where(x => x.Value > 0).ToList()
            : new List<(decimal Value, string Method, string Label)> { (decimal.Round(amount, 2), "", "") };

        TreasuryTransaction? entry = null;
        foreach (var part in parts)
        {
            var row = new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = direction,
                Amount = part.Value,
                Method = part.Method,
                Category = cat,
                Description = (string.IsNullOrEmpty(part.Label) ? desc : $"{desc} · {part.Label}") + (box is null ? "" : $" · {box.Name}"),
                UserId = actor.UserId,
                ReferenceNumber = reference,
                OfficeId = targetOffice,
                CashBoxId = box?.Id
            };
            _db.TreasuryTransactions.Add(row);
            entry ??= row;
        }
        await _db.SaveChangesAsync(ct);
        var splitText = string.Join(" + ", parts.Select(p => $"{Fmt.Money(p.Value)} {p.Label}"));
        _audit.Log(actor, "حركة خزينة", "TreasuryTransaction", entry!.Id.ToString(),
            $"{direction.Ar()} - {(splitTotal > 0 ? splitText : Fmt.Money(amount))} - {cat} - {desc}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<TreasuryTransaction>.Ok(entry);
    }
    /// <summary>
    /// إلغاء حركة خزينة بقيد عكسي: لا حذف ولا تعديل لمبلغ. تُسجَّل حركة معاكسة بنفس المبلغ والمرجع الجديد
    /// مع سبب مكتوب، وتُعلَّم الأصلية «ملغاة». يُرفض عكس الحركة مرتين، وعكس قيد عكسي، والعكس داخل فترة مقفولة.
    /// تحويل بين الخزينتين يُعكس بكلا طرفيه معًا حتى لا يختل رصيد مكتب دون الآخر.
    /// </summary>
    public async Task<OperationResult<int>> ReverseAsync(Actor actor, int transactionId, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<int>.Fail("إلغاء حركة الخزينة من صلاحية المالك أو المحاسب فقط.", "forbidden");

        var why = (reason ?? string.Empty).Trim();
        if (why.Length < 3)
            return OperationResult<int>.Fail("سبب الإلغاء مطلوب مكتوبًا (٣ أحرف على الأقل).", "reason_required");

        var original = await _db.TreasuryTransactions.FirstOrDefaultAsync(t => t.Id == transactionId, ct);
        if (original is null) return OperationResult<int>.Fail("الحركة غير موجودة.", "not_found");
        if (!actor.SeesAllOffices && original.OfficeId != actor.OfficeId)
            return OperationResult<int>.Fail("هذه الحركة ليست في مكتبك.", "forbidden");
        if (original.ReversalOfTransactionId is not null)
            return OperationResult<int>.Fail("هذه الحركة نفسها قيد عكسي، ولا يُعكس القيد العكسي.", "is_reversal");
        if (original.ReversedAtUtc is not null)
            return OperationResult<int>.Fail("هذه الحركة ملغاة بالفعل بقيد عكسي.", "already_reversed");
        // يوم مقفول بعد التقفيل: لا عكس على حركاته إلا بفتح مسجَّل (الفكرة ٤).
        if (_dayLocks is not null && await _dayLocks.IsLockedAsync(original.OccurredAtUtc, ct))
            return OperationResult<int>.Fail("يوم هذه الحركة مقفول بعد التقفيل — لا عكس إلا بفتح مسجَّل باسم المالك.", "day_locked");

        var targets = new List<TreasuryTransaction> { original };
        if (original.ReferenceNumber.StartsWith("TR-", StringComparison.Ordinal))
        {
            var pair = await _db.TreasuryTransactions
                .Where(t => t.ReferenceNumber == original.ReferenceNumber
                            && t.Id != original.Id
                            && t.ReversalOfTransactionId == null
                            && t.ReversedAtUtc == null)
                .ToListAsync(ct);
            targets.AddRange(pair);
        }

        var now = _clock.UtcNow;
        if (await LockedAsync(now, ct))
            return OperationResult<int>.Fail("الفترة المحاسبية مقفولة. افتحها من شاشة المحاسبة أولًا.", "period_locked");

        var reversalRef = $"REV-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        foreach (var t in targets)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = now,
                Direction = t.Direction == LedgerDirection.In ? LedgerDirection.Out : LedgerDirection.In,
                Amount = t.Amount,
                Category = "قيد عكسي",
                Description = $"إلغاء حركة #{t.Id} ({t.Category}: {t.Description}) — السبب: {why}",
                TripId = t.TripId,
                TicketId = t.TicketId,
                UserId = actor.UserId,
                ReferenceNumber = reversalRef,
                OfficeId = t.OfficeId,
                ReversalOfTransactionId = t.Id
            });
            t.ReversedAtUtc = now;
            t.ReversalReason = why;
        }

        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "قيد عكسي", "TreasuryTransaction", original.Id.ToString(),
            $"إلغاء حركة #{original.Id} بمبلغ {Fmt.Money(original.Amount)} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(targets.Count);
    }
}
