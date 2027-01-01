using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>المشرفون: إضافة وتعديل وإيقاف، مربوطون بالمكاتب.</summary>
public sealed class SupervisorService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public SupervisorService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Supervisors (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  ExternalId TEXT NULL,
  FullName TEXT NOT NULL,
  Phone TEXT NOT NULL DEFAULT '',
  OfficeId INTEGER NULL,
  Pay TEXT NOT NULL DEFAULT '0',
  IsActive INTEGER NOT NULL DEFAULT 1,
  CreatedAtUtc TEXT NOT NULL);", ct);

    public async Task<IReadOnlyList<Supervisor>> ListAsync(bool activeOnly = false, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.Supervisors.AsNoTracking().AsQueryable();
        if (activeOnly) q = q.Where(s => s.IsActive);
        return await q.OrderBy(s => s.FullName).ToListAsync(ct);
    }

    public async Task<OperationResult<Supervisor>> AddAsync(
        Actor actor, string fullName, string? phone, int? officeId, decimal pay, string? externalId = null,
        CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<Supervisor>.Fail("إدارة المشرفين من صلاحية المالك فقط.", "forbidden");
        var name = (fullName ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult<Supervisor>.Fail("اسم المشرف مطلوب (٣ أحرف على الأقل).", "invalid_name");
        var ph = (phone ?? string.Empty).Trim();
        if (ph.Length < 8) return OperationResult<Supervisor>.Fail("رقم الهاتف مطلوب.", "invalid_phone");
        if (pay < 0) return OperationResult<Supervisor>.Fail("البدل لا يكون سالبًا.", "invalid_pay");
        if (await _db.Supervisors.AnyAsync(s => s.FullName == name && s.Phone == ph, ct))
            return OperationResult<Supervisor>.Fail("هذا المشرف مسجَّل بالفعل.", "duplicate");

        var supervisor = new Supervisor
        {
            FullName = name, Phone = ph, OfficeId = officeId,
            Pay = decimal.Round(pay, 2), ExternalId = externalId,
            IsActive = true, CreatedAtUtc = _clock.UtcNow
        };
        _db.Supervisors.Add(supervisor);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة مشرف", "Supervisor", supervisor.Id.ToString(), $"{name} — {ph}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Supervisor>.Ok(supervisor);
    }

    public async Task<OperationResult> UpdateAsync(
        Actor actor, int id, string fullName, string? phone, int? officeId, decimal pay, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المشرفين من صلاحية المالك فقط.", "forbidden");
        var supervisor = await _db.Supervisors.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (supervisor is null) return OperationResult.Fail("المشرف غير موجود.", "not_found");
        var name = (fullName ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult.Fail("اسم المشرف مطلوب.", "invalid_name");
        supervisor.FullName = name;
        supervisor.Phone = (phone ?? string.Empty).Trim();
        supervisor.OfficeId = officeId;
        supervisor.Pay = decimal.Round(pay, 2);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعديل مشرف", "Supervisor", id.ToString(), name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> ToggleAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المشرفين من صلاحية المالك فقط.", "forbidden");
        var supervisor = await _db.Supervisors.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (supervisor is null) return OperationResult.Fail("المشرف غير موجود.", "not_found");
        supervisor.IsActive = active;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, active ? "تنشيط مشرف" : "إيقاف مشرف", "Supervisor", id.ToString(), supervisor.FullName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
