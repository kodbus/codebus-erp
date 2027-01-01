using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// الإجازات والطلبات (أمر main ٢٥ ديسمبر) بسلسلة موافقات: مدير المكتب ثم المالك.
/// طلب المدير أو المالك يتخطى خطوة المدير. لا حذف — رفض أو إلغاء بحالة وسطر تدقيق.
/// </summary>
public sealed class LeaveService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public LeaveService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    { _db = db; _clock = clock; _audit = audit; }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS LeaveRequests (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Number TEXT NOT NULL DEFAULT '',
  EmployeeId INTEGER NOT NULL,
  EmployeeName TEXT NOT NULL DEFAULT '',
  Kind TEXT NOT NULL DEFAULT 'annual',
  FromUtc TEXT NOT NULL, ToUtc TEXT NOT NULL, Days INTEGER NOT NULL DEFAULT 1,
  Reason TEXT NULL,
  Status INTEGER NOT NULL DEFAULT 1,
  ManagerAtUtc TEXT NULL, ManagerByUserId INTEGER NULL,
  OwnerAtUtc TEXT NULL, OwnerByUserId INTEGER NULL,
  DecisionNote TEXT NULL,
  OfficeId INTEGER NOT NULL DEFAULT 0, CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL);", ct);
    }

    public async Task<OperationResult<LeaveRequest>> CreateAsync(Actor actor, int employeeId, string? kind,
        DateTime fromUtc, DateTime toUtc, string? reason, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<LeaveRequest>.Fail("الموظف غير موجود.", "employee_not_found");
        if (toUtc < fromUtc) return OperationResult<LeaveRequest>.Fail("تاريخ النهاية قبل البداية.", "invalid_range");
        var days = Math.Max(1, (int)Math.Ceiling((toUtc.Date - fromUtc.Date).TotalDays) + 1);
        var k = new[] { "annual", "sick", "unpaid", "other" }.Contains(kind) ? kind! : "annual";

        var prefix = "LV-" + Fmt.ToCairo(_clock.UtcNow).ToString("yyyyMMdd") + "-";
        var last = await _db.LeaveRequests.AsNoTracking().Where(l => l.Number.StartsWith(prefix))
            .OrderByDescending(l => l.Number).Select(l => l.Number).FirstOrDefaultAsync(ct);
        var seq = 1;
        if (last is not null && int.TryParse(last[^4..], out var n)) seq = n + 1;

        var req = new LeaveRequest
        {
            Number = prefix + seq.ToString("D4"),
            EmployeeId = emp.Id, EmployeeName = emp.FullName, Kind = k,
            FromUtc = fromUtc.Date, ToUtc = toUtc.Date, Days = days,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim(),
            Status = LeaveStatus.Pending,
            OfficeId = emp.OfficeId ?? actor.OfficeId ?? 0,
            CreatedByUserId = actor.UserId, CreatedAtUtc = _clock.UtcNow
        };
        _db.LeaveRequests.Add(req);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "طلب إجازة", "LeaveRequest", req.Id.ToString(),
            $"{req.Number} — {emp.FullName} — {LeaveRequest.KindName(k)} — {days} يومًا — بانتظار موافقة المدير");
        await _db.SaveChangesAsync(ct);
        return OperationResult<LeaveRequest>.Ok(req);
    }

    public async Task<IReadOnlyList<LeaveRequest>> ListAsync(int? officeId, string? status, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.LeaveRequests.AsNoTracking().AsQueryable();
        if (officeId is int oid) q = q.Where(l => l.OfficeId == oid);
        if (Enum.TryParse<LeaveStatus>(status, true, out var st)) q = q.Where(l => l.Status == st);
        return await q.OrderByDescending(l => l.CreatedAtUtc).Take(400).ToListAsync(ct);
    }

    /// <summary>خطوة موافقة واحدة: المدير يرفع الطلب للمالك، والمالك يعتمده. الرفض يُغلق الطلب.</summary>
    public async Task<OperationResult<LeaveRequest>> DecideAsync(Actor actor, int id, bool approve, string? note = null,
        CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var req = await _db.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (req is null) return OperationResult<LeaveRequest>.Fail("الطلب غير موجود.", "not_found");
        if (req.Status is LeaveStatus.Approved or LeaveStatus.Rejected or LeaveStatus.Cancelled)
            return OperationResult<LeaveRequest>.Fail("الطلب مُغلق بالفعل.", "already_closed");

        var isOwner = actor.Role == Role.Owner;
        var isManager = actor.Role == Role.Manager;
        if (!isOwner && !isManager)
            return OperationResult<LeaveRequest>.Fail("الموافقة من صلاحية المدير أو المالك.", "forbidden");

        if (!approve)
        {
            req.Status = LeaveStatus.Rejected;
            req.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
            req.ManagerAtUtc ??= _clock.UtcNow;
            req.ManagerByUserId ??= actor.UserId;
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "رفض إجازة", "LeaveRequest", req.Id.ToString(), $"{req.Number} — {req.EmployeeName} — {req.DecisionNote}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<LeaveRequest>.Ok(req);
        }

        if (isManager && req.Status == LeaveStatus.Pending)
        {
            req.Status = LeaveStatus.ManagerApproved;
            req.ManagerAtUtc = _clock.UtcNow;
            req.ManagerByUserId = actor.UserId;
            if (!string.IsNullOrWhiteSpace(note)) req.DecisionNote = note!.Trim();
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "موافقة المدير على إجازة", "LeaveRequest", req.Id.ToString(),
                $"{req.Number} — {req.EmployeeName} — {req.Days} يومًا — بانتظار اعتماد المالك");
            await _db.SaveChangesAsync(ct);
            return OperationResult<LeaveRequest>.Ok(req);
        }

        // المالك يعتمد مباشرة (ويتخطى خطوة المدير إن لم تكن تمت).
        req.Status = LeaveStatus.Approved;
        req.ManagerAtUtc ??= _clock.UtcNow;
        req.ManagerByUserId ??= actor.UserId;
        req.OwnerAtUtc = _clock.UtcNow;
        req.OwnerByUserId = actor.UserId;
        if (!string.IsNullOrWhiteSpace(note)) req.DecisionNote = note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "اعتماد إجازة", "LeaveRequest", req.Id.ToString(),
            $"{req.Number} — {req.EmployeeName} — {req.Days} يومًا — معتمد");
        await _db.SaveChangesAsync(ct);
        return OperationResult<LeaveRequest>.Ok(req);
    }
}
