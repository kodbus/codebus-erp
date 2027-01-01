using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تسوية فرق المطابقة (قرار المالك ٢٥ ديسمبر): طلب يذكر السبب والمبلغ والحسابين،
/// ولا يُرحَّل قيده إلا بموافقة **المالك**. لا تصحيح تلقائي ولا حذف — الفرق يبقى ظاهرًا حتى الاعتماد.
/// </summary>
public sealed class ReconSettlementService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public ReconSettlementService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public static string StatusName(string status) => status switch
    {
        "approved" => "معتمدة ومرحّلة",
        "rejected" => "مرفوضة",
        _ => "بانتظار موافقة المالك"
    };

    public static bool IsKnownAccount(string code)
        => AccountService.Seed.Any(a => a.Code == code) || (code.StartsWith("1010-") && int.TryParse(code[5..], out _));

    public async Task<OperationResult<ReconSettlement>> CreateAsync(Actor actor, int officeId, decimal amount,
        string? debitAccount, string? creditAccount, string? reason, CancellationToken ct = default)
    {
        if (amount <= 0m) return OperationResult<ReconSettlement>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var dr = (debitAccount ?? "").Trim();
        var cr = (creditAccount ?? "").Trim();
        if (!IsKnownAccount(dr) || !IsKnownAccount(cr))
            return OperationResult<ReconSettlement>.Fail("الحسابان من دليل الحسابات القائم فقط — لا يُنشأ حساب جديد.", "unknown_account");
        if (dr == cr) return OperationResult<ReconSettlement>.Fail("الحساب المدين والدائن لا يكونان حسابًا واحدًا.", "same_account");
        var why = (reason ?? "").Trim();
        if (why.Length < 3) return OperationResult<ReconSettlement>.Fail("سبب التسوية مكتوب إلزامي (٣ أحرف على الأقل).", "reason_required");
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == officeId, ct);
        if (office is null) return OperationResult<ReconSettlement>.Fail("المكتب غير موجود.", "office_not_found");
        if (!actor.CanAccessOffice(officeId)) return OperationResult<ReconSettlement>.Fail("هذا المكتب خارج نطاقك.", "forbidden_office");

        var now = _clock.UtcNow;
        var row = new ReconSettlement
        {
            OfficeId = officeId,
            OfficeName = office.Name,
            Amount = decimal.Round(amount, 2),
            DebitAccount = dr,
            CreditAccount = cr,
            Reason = why,
            Status = "pending",
            Reference = $"RS-{now:yyyyMMddHHmmss}-{officeId}",
            RequestedByUserId = actor.UserId,
            RequestedByName = actor.UserName,
            RequestedAtUtc = now
        };
        _db.ReconSettlements.Add(row);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب تسوية مطابقة", "ReconSettlement", row.Id.ToString(),
            $"{office.Name} — {Fmt.Money(row.Amount)} — مدين {dr} / دائن {cr} — {why}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ReconSettlement>.Ok(row);
    }

    /// <summary>الاعتماد للمالك وحده، وهو الذي يُرحّل القيد. الرفض بسبب مكتوب.</summary>
    public async Task<OperationResult<ReconSettlement>> DecideAsync(Actor actor, int id, bool approve,
        string? note, CancellationToken ct = default)
    {
        var row = await _db.ReconSettlements.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (row is null) return OperationResult<ReconSettlement>.Fail("الطلب غير موجود.", "not_found");
        if (row.Status != "pending") return OperationResult<ReconSettlement>.Fail($"الطلب {StatusName(row.Status)}.", "not_pending");
        if (actor.Role != Role.Owner)
            return OperationResult<ReconSettlement>.Fail("تسوية فرق المطابقة يعتمدها المالك فقط.", "owner_only");
        var why = (note ?? "").Trim();
        if (!approve && why.Length < 3) return OperationResult<ReconSettlement>.Fail("سبب الرفض مكتوب إلزامي.", "reason_required");

        var now = _clock.UtcNow;
        row.DecidedByUserId = actor.UserId;
        row.DecidedByName = actor.UserName;
        row.DecidedAtUtc = now;
        row.DecisionNote = why.Length == 0 ? "اعتُمدت" : why;

        if (!approve)
        {
            row.Status = "rejected";
            _audit.Log(actor, "رفض تسوية مطابقة", "ReconSettlement", row.Id.ToString(), $"{row.OfficeName} — {Fmt.Money(row.Amount)} — {why}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<ReconSettlement>.Ok(row);
        }

        var entry = new JournalEntry
        {
            EntryDate = Fmt.ToCairo(now).ToString("yyyy-MM-dd"),
            CreatedAtUtc = now,
            Memo = $"تسوية مطابقة معتمدة — {row.OfficeName} — {row.Reason}",
            SourceType = "reconsettle",
            SourceId = row.Id.ToString(),
            OfficeId = row.OfficeId,
            CreatedBy = actor.UserName,
            Reference = row.Reference
        };
        entry.Lines.Add(new JournalLine { AccountCode = row.DebitAccount, Debit = row.Amount, Credit = 0m, Memo = "تسوية مطابقة — مدين" });
        entry.Lines.Add(new JournalLine { AccountCode = row.CreditAccount, Debit = 0m, Credit = row.Amount, Memo = "تسوية مطابقة — دائن" });
        _db.JournalEntries.Add(entry);
        await _db.SaveChangesAsync(ct);
        row.JournalEntryId = entry.Id;
        row.Status = "approved";
        _audit.Log(actor, "اعتماد تسوية مطابقة وترحيلها", "ReconSettlement", row.Id.ToString(),
            $"{row.OfficeName} — {Fmt.Money(row.Amount)} — مدين {row.DebitAccount} / دائن {row.CreditAccount} — قيد #{entry.Id}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<ReconSettlement>.Ok(row);
    }

    public async Task<IReadOnlyList<ReconSettlement>> ListAsync(int? officeId, CancellationToken ct = default)
    {
        var query = _db.ReconSettlements.AsNoTracking().AsQueryable();
        if (officeId is int office) query = query.Where(s => s.OfficeId == office);
        return await query.OrderByDescending(s => s.Id).Take(200).ToListAsync(ct);
    }
}
