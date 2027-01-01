using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٥٨: المكافآت والحوافز. مسودة تُراجع، ثم اعتماد:
/// إما صرف نقدًا من خزينة مكتب الموظف (قيد تلقائي على حساب الأجور ٥٠٥٠)،
/// وإما مع مرتب الشهر المحدد — تدخل صافي المرتب وتُعلَّم مصروفة عند اعتماد تشغيل المرتبات.
/// </summary>
public sealed class BonusService
{
    public static readonly string[] Kinds = { "حافز", "مكافأة استثنائية", "مكافأة عيد", "مكافأة إنتاج", "أخرى" };

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public BonusService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeBonuses (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, EmployeeId INTEGER NOT NULL, EmployeeName TEXT NOT NULL,
  Kind TEXT NOT NULL, Amount TEXT NOT NULL, Reason TEXT NULL, ForMonth TEXT NOT NULL,
  WithPayroll INTEGER NOT NULL DEFAULT 1, Status TEXT NOT NULL, TreasuryTransactionId INTEGER NULL,
  JournalEntryId INTEGER NULL, PaidInPayrollRunId INTEGER NULL, PaidAtUtc TEXT NULL,
  CreatedAtUtc TEXT NOT NULL, CreatedByUserId INTEGER NOT NULL DEFAULT 0, ApprovedAtUtc TEXT NULL,
  ApprovedByUserId INTEGER NULL);", ct);
    }

    public async Task<IReadOnlyList<EmployeeBonus>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.EmployeeBonuses.AsNoTracking()
            .OrderBy(b => b.Status == "معتمد").ThenByDescending(b => b.Id).ToListAsync(ct);
    }

    /// <summary>مجموع مكافآت موظف في شهر لم تُصرف بعد — تُضاف إلى صافي جدول المرتبات.</summary>
    public async Task<decimal> PendingForMonthAsync(int employeeId, string period, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var rows = await _db.EmployeeBonuses.AsNoTracking()
            .Where(b => b.EmployeeId == employeeId && b.Status == "معتمد" && b.WithPayroll
                && b.PaidInPayrollRunId == null && b.ForMonth == period)
            .Select(b => b.Amount).ToListAsync(ct);
        return decimal.Round(rows.Sum(), 2);
    }

    public async Task<OperationResult<EmployeeBonus>> SaveDraftAsync(Actor actor, int id, int employeeId, string? kind,
        decimal amount, string? reason, string? forMonth, bool withPayroll, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<EmployeeBonus>.Fail("المكافآت من صلاحية المالك أو المدير.", "forbidden");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<EmployeeBonus>.Fail("الموظف غير موجود.", "employee_not_found");
        if (amount <= 0) return OperationResult<EmployeeBonus>.Fail("مبلغ المكافأة يجب أن يكون أكبر من صفر.", "invalid_amount");
        if (amount > 1_000_000m) return OperationResult<EmployeeBonus>.Fail("المبلغ غير معقول.", "amount_too_large");

        var p = (forMonth ?? string.Empty).Trim();
        if (p.Length == 0) p = PayrollService.CurrentPeriod();
        if (!DateTime.TryParseExact(p + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            return OperationResult<EmployeeBonus>.Fail("صيغة الشهر غير صحيحة (yyyy-MM).", "invalid_period");
        var k = kind is not null && Kinds.Contains(kind.Trim()) ? kind.Trim() : "أخرى";

        EmployeeBonus? b = id > 0 ? await _db.EmployeeBonuses.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        if (id > 0 && b is null) return OperationResult<EmployeeBonus>.Fail("المكافأة غير موجودة.", "not_found");
        if (b is not null && b.Status == "معتمد")
            return OperationResult<EmployeeBonus>.Fail("المكافأة معتمدة — لا تُعدَّل.", "already_approved");
        if (b is null)
        {
            b = new EmployeeBonus { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId };
            _db.EmployeeBonuses.Add(b);
        }
        b.EmployeeId = emp.Id;
        b.EmployeeName = emp.FullName;
        b.Kind = k;
        b.Amount = decimal.Round(amount, 2);
        b.Reason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim();
        b.ForMonth = p;
        b.WithPayroll = withPayroll;
        b.Status = "مسودة";
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل مكافأة" : "مكافأة جديدة", "EmployeeBonus", b.Id.ToString(),
            $"{emp.FullName} — {k} — {Fmt.Money(b.Amount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeBonus>.Ok(b);
    }

    /// <summary>اعتماد المكافأة: نقدًا من الخزينة، أو مع مرتب الشهر (بلا حركة خزينة الآن).</summary>
    public async Task<OperationResult<EmployeeBonus>> ApproveAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<EmployeeBonus>.Fail("اعتماد المكافآت من صلاحية المالك أو المدير.", "forbidden");
        var b = await _db.EmployeeBonuses.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return OperationResult<EmployeeBonus>.Fail("المكافأة غير موجودة.", "not_found");
        if (b.Status == "معتمد") return OperationResult<EmployeeBonus>.Fail("المكافأة معتمدة بالفعل.", "already_approved");

        if (!b.WithPayroll)
        {
            var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == b.EmployeeId, ct);
            var movement = new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = LedgerDirection.Out,
                Amount = b.Amount,
                Category = "أجور ومكافآت",
                Description = $"مكافأة {b.Kind} — {b.EmployeeName}" + (b.Reason is null ? "" : $" ({b.Reason})"),
                UserId = actor.UserId,
                ReferenceNumber = $"BON-{b.Id}",
                OfficeId = emp?.OfficeId ?? actor.OfficeId
            };
            _db.TreasuryTransactions.Add(movement);
            await _db.SaveChangesAsync(ct);
            var posted = await _db.JournalEntries.AsNoTracking()
                .FirstOrDefaultAsync(j => j.SourceType == TreasuryPostingService.SourceType && j.SourceId == movement.Id.ToString(), ct);
            b.TreasuryTransactionId = movement.Id;
            b.JournalEntryId = posted?.Id;
            b.PaidAtUtc = _clock.UtcNow;
        }

        b.Status = "معتمد";
        b.ApprovedAtUtc = _clock.UtcNow;
        b.ApprovedByUserId = actor.UserId;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "اعتماد مكافأة", "EmployeeBonus", b.Id.ToString(),
            $"{b.EmployeeName} — {Fmt.Money(b.Amount)} — {(b.WithPayroll ? $"مع مرتب {b.ForMonth}" : "نقدًا من الخزينة")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeBonus>.Ok(b);
    }
}
