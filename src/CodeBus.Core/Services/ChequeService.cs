using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الشيكات الواردة والصادرة (البند ٢٦): سجل لكل شيك ببنكه ورقمه وطرفه ومبلغه واستحقاقه،
/// ودورة حالته (مسجَّل ← تحت التحصيل ← محصَّل / مرتجع / ملغى).
/// لا يُرحَّل أي قيد عند التحصيل حتى يحدد المالك الحساب الذي يقبض فيه.
/// </summary>
public sealed class ChequeService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public ChequeService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed class ChequeInput
    {
        public int Direction { get; set; } = 1;
        public int? BankId { get; set; }
        public string? BankName { get; set; }
        public string? Number { get; set; }
        public string? Party { get; set; }
        public decimal Amount { get; set; }
        public string? DueDate { get; set; }
        public string? Note { get; set; }
    }

    public async Task<List<Cheque>> ListAsync(Actor actor, CancellationToken ct = default)
    {
        var q = _db.Cheques.AsNoTracking().AsQueryable();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid) q = q.Where(c => c.OfficeId == oid || c.OfficeId == null);
        return await q.OrderBy(c => c.Status == ChequeStatus.Collected || c.Status == ChequeStatus.Cancelled)
            .ThenBy(c => c.DueDate).ThenBy(c => c.Id).Take(300).ToListAsync(ct);
    }

    public async Task<OperationResult<Cheque>> CreateAsync(Actor actor, ChequeInput input, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Cheque>.Fail("تسجيل الشيكات من صلاحية المالك أو المحاسب.", "forbidden");
        if (string.IsNullOrWhiteSpace(input.Number) || input.Number!.Trim().Length < 1)
            return OperationResult<Cheque>.Fail("رقم الشيك مطلوب.", "invalid_number");
        if (string.IsNullOrWhiteSpace(input.Party) || input.Party!.Trim().Length < 2)
            return OperationResult<Cheque>.Fail("اسم الطرف مطلوب.", "invalid_party");
        if (input.Amount <= 0) return OperationResult<Cheque>.Fail("مبلغ الشيك يجب أن يكون أكبر من صفر.", "invalid_amount");

        var bankName = (input.BankName ?? string.Empty).Trim();
        if (input.BankId is int bid && bid > 0)
        {
            var bank = await _db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bid, ct);
            if (bank is null) return OperationResult<Cheque>.Fail("البنك غير موجود.", "bank_not_found");
            bankName = bank.Name;
        }
        if (bankName.Length == 0) return OperationResult<Cheque>.Fail("اسم البنك مطلوب.", "invalid_bank");

        DateTime due;
        if (string.IsNullOrWhiteSpace(input.DueDate) || !DateTime.TryParse(input.DueDate, out due))
            return OperationResult<Cheque>.Fail("تاريخ الاستحقاق مطلوب.", "invalid_due");
        due = due.Date;

        var chq = new Cheque
        {
            Direction = input.Direction == 2 ? ChequeDirection.Outgoing : ChequeDirection.Incoming,
            BankId = input.BankId is > 0 ? input.BankId : null,
            BankName = bankName,
            Number = input.Number!.Trim(),
            Party = input.Party!.Trim(),
            Amount = decimal.Round(input.Amount, 2),
            DueDate = due,
            Status = ChequeStatus.Registered,
            OfficeId = actor.OfficeId,
            Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note!.Trim(),
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId
        };
        _db.Cheques.Add(chq);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تسجيل شيك", "Cheque", chq.Id.ToString(),
            $"شيك {Cheque.DirectionName(chq.Direction)} رقم {chq.Number} — {chq.Party} — {Fmt.Money(chq.Amount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Cheque>.Ok(chq);
    }

    /// <summary>
    /// تحصيل الشيك على خزنة يختارها المستخدم (قرار المالك ٢٥ ديسمبر): حركة خزينة على الخزنة المختارة
    /// (قبض للوارد وصرف للصادر) وقيد متوازن على حساب خزينة مكتبها يُرحَّل تلقائيًا مع الحركة.
    /// طرف القيد الآخر يتبع قاعدة الترحيل القائمة: الوارد «تحصيل» يقفل الذمم 1100، والصادر يتبع تصنيف المصروف.
    /// </summary>
    public async Task<OperationResult<Cheque>> CollectAsync(Actor actor, int id, int cashBoxId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Cheque>.Fail("تحصيل الشيك من صلاحية المالك أو المحاسب.", "forbidden");
        var chq = await _db.Cheques.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chq is null) return OperationResult<Cheque>.Fail("الشيك غير موجود.", "not_found");
        if (chq.Status is ChequeStatus.Collected or ChequeStatus.Cancelled)
            return OperationResult<Cheque>.Fail("الشيك محصَّل أو ملغى — لا يُحصَّل مرتين.", "final_state");
        var box = await _db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == cashBoxId, ct);
        if (box is null || !box.IsActive) return OperationResult<Cheque>.Fail("اختر خزنة نشطة.", "bad_cash_box");
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && box.OfficeId != oid)
            return OperationResult<Cheque>.Fail("الخزنة تتبع مكتبًا آخر.", "bad_cash_box");

        var incoming = chq.Direction == ChequeDirection.Incoming;
        var movement = new TreasuryTransaction
        {
            OccurredAtUtc = _clock.UtcNow,
            Direction = incoming ? LedgerDirection.In : LedgerDirection.Out,
            Amount = chq.Amount,
            Category = incoming ? "تحصيل شيك" : "صرف شيك",
            Description = $"{(incoming ? "تحصيل" : "صرف")} شيك {chq.Number} — {chq.Party} · {box.Name}",
            UserId = actor.UserId,
            ReferenceNumber = $"CHQ-{chq.Id}",
            OfficeId = box.OfficeId,
            CashBoxId = box.Id
        };
        _db.TreasuryTransactions.Add(movement);
        await _db.SaveChangesAsync(ct);   // يُرحَّل القيد تلقائيًا مع الحركة

        chq.Status = ChequeStatus.Collected;
        chq.CollectedAtUtc = _clock.UtcNow;
        chq.CashBoxId = box.Id;
        chq.TreasuryTransactionId = movement.Id;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحصيل شيك", "Cheque", chq.Id.ToString(),
            $"شيك {Cheque.DirectionName(chq.Direction)} {chq.Number} — {Fmt.Money(chq.Amount)} على خزنة {box.Name} (مكتب {box.OfficeId})");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Cheque>.Ok(chq);
    }

    /// <summary>
    /// تحصيل الشيك الوارد **بنكيًا** (قرار المالك ٢٥ ديسمبر): مدين البنك ١٠٢٠ / دائن الذمم ١١٠٠،
    /// بلا خزنة. والتحصيل النقدي يبقى على الخزنة. لا يُحصَّل الشيك مرتين.
    /// </summary>
    public async Task<OperationResult<Cheque>> CollectToBankAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Cheque>.Fail("تحصيل الشيك من صلاحية المالك أو المحاسب.", "forbidden");
        var chq = await _db.Cheques.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chq is null) return OperationResult<Cheque>.Fail("الشيك غير موجود.", "not_found");
        if (chq.Direction != ChequeDirection.Incoming)
            return OperationResult<Cheque>.Fail("التحصيل البنكي للشيكات الواردة فقط — الشيك الصادر يُصرف من الخزنة.", "not_incoming");
        if (chq.Status is ChequeStatus.Collected or ChequeStatus.Cancelled)
            return OperationResult<Cheque>.Fail("الشيك محصَّل أو ملغى — لا يُحصَّل مرتين.", "final_state");

        var movement = new TreasuryTransaction
        {
            OccurredAtUtc = _clock.UtcNow,
            Direction = LedgerDirection.In,
            Amount = chq.Amount,
            Method = "bank",
            Category = "تحصيل شيك",
            Description = $"تحصيل بنكي لشيك {chq.Number} — {chq.Party}",
            UserId = actor.UserId,
            ReferenceNumber = $"CHQ-{chq.Id}",
            OfficeId = actor.OfficeId
        };
        _db.TreasuryTransactions.Add(movement);
        await _db.SaveChangesAsync(ct);   // يُرحَّل القيد تلقائيًا: مدين 1020 / دائن 1100

        chq.Status = ChequeStatus.Collected;
        chq.CollectedAtUtc = _clock.UtcNow;
        chq.TreasuryTransactionId = movement.Id;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تحصيل شيك بنكي", "Cheque", chq.Id.ToString(),
            $"شيك وارد {chq.Number} — {Fmt.Money(chq.Amount)} — مدين 1020 بنك / دائن 1100");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Cheque>.Ok(chq);
    }

    public async Task<OperationResult<Cheque>> SetStatusAsync(Actor actor, int id, int status, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<Cheque>.Fail("تغيير حالة الشيك من صلاحية المالك أو المحاسب.", "forbidden");
        if (status is < 1 or > 5) return OperationResult<Cheque>.Fail("حالة غير معروفة.", "invalid_status");
        var chq = await _db.Cheques.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chq is null) return OperationResult<Cheque>.Fail("الشيك غير موجود.", "not_found");
        if (chq.Status is ChequeStatus.Collected or ChequeStatus.Cancelled)
            return OperationResult<Cheque>.Fail("الشيك محصَّل أو ملغى — لا تتغير حالته.", "final_state");

        var target = (ChequeStatus)status;
        chq.Status = target;
        chq.CollectedAtUtc = target == ChequeStatus.Collected ? _clock.UtcNow : null;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تغيير حالة شيك", "Cheque", chq.Id.ToString(),
            $"شيك {chq.Number} ({chq.Party}) ← {Cheque.StatusName(target)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Cheque>.Ok(chq);
    }
}
