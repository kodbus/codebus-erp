using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الموظفون وتحصيلهم. التحصيل يُسجَّل مرتين في لحظة واحدة: حركة خزينة «داخل» بمبلغه،
/// وسطر تحصيل مربوط بتلك الحركة — فلا رصيد مزدوج ولا تحصيل بلا أثر في الخزينة.
/// </summary>
public sealed class CollectionService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AccountingService? _accounting;

    public CollectionService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService? accounting = null)
    {
        _db = db; _clock = clock; _audit = audit; _accounting = accounting;
    }

    public static readonly string[] Methods = { "نقدي", "فودافون كاش", "انستاباي", "تحويل بنكي" };

    /// <summary>جداول جديدة على قاعدة قائمة: تُنشأ إن لم تكن موجودة، بلا مساس بأي جدول قديم.</summary>
    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Employees (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  ExternalId TEXT NULL,
  FullName TEXT NOT NULL,
  Job TEXT NOT NULL DEFAULT 'موظف حجز',
  OfficeId INTEGER NULL,
  Salary TEXT NOT NULL DEFAULT '0',
  Phone TEXT NULL,
  NationalId TEXT NULL,
  Pin TEXT NULL,
  IsActive INTEGER NOT NULL DEFAULT 1,
  CreatedAtUtc TEXT NOT NULL DEFAULT '2026-01-01T00:00:00');", ct);

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeCollections (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  EmployeeId INTEGER NOT NULL,
  OfficeId INTEGER NOT NULL,
  Amount TEXT NOT NULL,
  Method TEXT NOT NULL DEFAULT 'نقدي',
  Note TEXT NULL,
  OccurredAtUtc TEXT NOT NULL,
  UserId INTEGER NOT NULL,
  ReferenceNumber TEXT NOT NULL DEFAULT '',
  TreasuryTransactionId INTEGER NOT NULL DEFAULT 0);", ct);
    }

    public async Task<IReadOnlyList<Employee>> ListEmployeesAsync(int? officeId = null, bool activeOnly = true, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.Employees.AsNoTracking().AsQueryable();
        if (activeOnly) q = q.Where(e => e.IsActive);
        if (officeId is not null) q = q.Where(e => e.OfficeId == officeId);
        return await q.OrderBy(e => e.FullName).ToListAsync(ct);
    }

    public async Task<OperationResult<Employee>> AddEmployeeAsync(
        Actor actor, string fullName, string? job, int? officeId, decimal salary, string? phone, string? pin,
        string? externalId = null, decimal allowances = 0m, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<Employee>.Fail("إضافة الموظفين من صلاحية المالك فقط.", "forbidden");

        var name = (fullName ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult<Employee>.Fail("اسم الموظف مطلوب (٣ أحرف على الأقل).", "invalid_name");
        if (salary < 0) return OperationResult<Employee>.Fail("الراتب لا يكون سالبًا.", "invalid_salary");
        if (officeId is not null && !await _db.Offices.AnyAsync(o => o.Id == officeId, ct))
            return OperationResult<Employee>.Fail("المكتب غير موجود.", "office_not_found");
        if (await _db.Employees.AnyAsync(e => e.FullName == name && e.OfficeId == officeId, ct))
            return OperationResult<Employee>.Fail("يوجد موظف بنفس الاسم في هذا المكتب.", "duplicate");

        var emp = new Employee
        {
            FullName = name,
            Job = string.IsNullOrWhiteSpace(job) ? "موظف حجز" : job!.Trim(),
            OfficeId = officeId,
            Salary = decimal.Round(salary, 2),
            Allowances = decimal.Round(Math.Max(0m, allowances), 2),
            Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim(),
            Pin = string.IsNullOrWhiteSpace(pin) ? null : pin!.Trim(),
            ExternalId = externalId,
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.Employees.Add(emp);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة موظف", "Employee", emp.Id.ToString(), $"{emp.FullName} — {emp.Job}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Employee>.Ok(emp);
    }

    /// <summary>تسجيل تحصيل من موظف: حركة خزينة داخل + سطر تحصيل بنفس الرقم المرجعي.</summary>
    public async Task<OperationResult<EmployeeCollection>> CollectAsync(
        Actor actor, int employeeId, decimal amount, string? method, string? note, int? officeId = null,
        CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.AddTreasuryEntry))
            return OperationResult<EmployeeCollection>.Fail("تسجيل التحصيل من صلاحية المالك أو المحاسب.", "forbidden");
        if (amount <= 0) return OperationResult<EmployeeCollection>.Fail("مبلغ التحصيل يجب أن يكون أكبر من صفر.", "invalid_amount");

        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<EmployeeCollection>.Fail("الموظف غير موجود.", "employee_not_found");
        if (!emp.IsActive) return OperationResult<EmployeeCollection>.Fail("الموظف موقوف. راجع المالك.", "employee_inactive");

        int targetOffice;
        if (emp.OfficeId is not null) targetOffice = emp.OfficeId.Value;
        else if (officeId is not null) targetOffice = officeId.Value;
        else if (actor.OfficeId is not null) targetOffice = actor.OfficeId.Value;
        else return OperationResult<EmployeeCollection>.Fail("الموظف غير مرتبط بمكتب. راجع المالك.", "no_office");

        if (!actor.SeesAllOffices && actor.OfficeId != targetOffice)
            return OperationResult<EmployeeCollection>.Fail("لا يمكنك تحصيل موظف في مكتب آخر.", "forbidden_office");
        if (!await _db.Offices.AnyAsync(o => o.Id == targetOffice, ct))
            return OperationResult<EmployeeCollection>.Fail("المكتب غير موجود.", "office_not_found");

        if (_accounting is not null && await _accounting.IsLockedAsync(_clock.UtcNow, ct))
            return OperationResult<EmployeeCollection>.Fail("الفترة المحاسبية مقفولة. افتحها من شاشة المحاسبة أولًا.", "period_locked");

        var m = (method ?? "نقدي").Trim();
        if (Array.IndexOf(Methods, m) < 0) m = "نقدي";
        var n = (note ?? string.Empty).Trim();
        var value = decimal.Round(amount, 2);
        var reference = $"COL-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var now = _clock.UtcNow;

        var movement = new TreasuryTransaction
        {
            OccurredAtUtc = now,
            Direction = LedgerDirection.In,
            Amount = value,
            Category = "تحصيل موظف",
            Description = $"تحصيل · {emp.FullName}" + (n.Length > 0 ? " — " + n : string.Empty),
            UserId = actor.UserId,
            ReferenceNumber = reference,
            OfficeId = targetOffice
        };
        _db.TreasuryTransactions.Add(movement);
        await _db.SaveChangesAsync(ct);

        var row = new EmployeeCollection
        {
            EmployeeId = emp.Id,
            OfficeId = targetOffice,
            Amount = value,
            Method = m,
            Note = n.Length > 0 ? n : null,
            OccurredAtUtc = now,
            UserId = actor.UserId,
            ReferenceNumber = reference,
            TreasuryTransactionId = movement.Id
        };
        _db.EmployeeCollections.Add(row);
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "تحصيل من موظف", "EmployeeCollection", row.Id.ToString(),
            $"{emp.FullName} — {Fmt.Money(value)} — {m} — مرجع {reference}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<EmployeeCollection>.Ok(row);
    }

    /// <summary>إجمالي ما حصّله كل موظف: عدد التحصيلات، الإجمالي، وآخر تحصيل.</summary>
    public async Task<IReadOnlyList<EmployeeCollectionSummary>> SummaryAsync(int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var employees = await ListEmployeesAsync(officeId, activeOnly: false, ct);
        var q = _db.EmployeeCollections.AsNoTracking().AsQueryable();
        if (officeId is not null) q = q.Where(c => c.OfficeId == officeId);
        var rows = await q.ToListAsync(ct);

        return employees.Select(e =>
        {
            var mine = rows.Where(r => r.EmployeeId == e.Id).ToList();
            return new EmployeeCollectionSummary(
                e.Id, e.FullName, e.Job, e.OfficeId, e.IsActive,
                mine.Count, mine.Sum(x => x.Amount), mine.Count == 0 ? null : mine.Max(x => x.OccurredAtUtc));
        }).ToList();
    }

    public async Task<IReadOnlyList<EmployeeCollection>> RecentAsync(int take = 100, int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.EmployeeCollections.AsNoTracking().Include(c => c.Employee).AsQueryable();
        if (officeId is not null) q = q.Where(c => c.OfficeId == officeId);
        return await q.OrderByDescending(c => c.Id).Take(take).ToListAsync(ct);
    }
}

public sealed record EmployeeCollectionSummary(
    int EmployeeId, string FullName, string Job, int? OfficeId, bool IsActive,
    int Count, decimal Total, DateTime? LastAtUtc);
