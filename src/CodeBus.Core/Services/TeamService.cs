using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// فرق الموظفين (البند ٥٣): إنشاء فريق بمدير، وإلحاق الموظفين به.
/// تجميع إداري فقط: لا رواتب ولا صلاحيات ولا حضور.
/// </summary>
public sealed class TeamService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public TeamService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public sealed record Row(int Id, string Name, string Manager, int Members, bool IsActive);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Teams (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, ManagerEmployeeId INTEGER NULL,
  Note TEXT NULL, IsActive INTEGER NOT NULL DEFAULT 1, OfficeId INTEGER NULL, CreatedAtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0);", ct);
        try
        {
            await _db.Database.ExecuteSqlRawAsync("ALTER TABLE Employees ADD COLUMN TeamId INTEGER NULL;", ct);
        }
        catch
        {
            // العمود موجود بالفعل.
        }
    }

    public async Task<IReadOnlyList<Row>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var teams = await _db.Teams.AsNoTracking().OrderByDescending(t => t.IsActive).ThenBy(t => t.Name).ToListAsync(ct);
        var emps = await _db.Employees.AsNoTracking().Select(e => new { e.Id, e.FullName, e.TeamId }).ToListAsync(ct);
        return teams.Select(t => new Row(t.Id, t.Name,
            emps.FirstOrDefault(e => e.Id == t.ManagerEmployeeId)?.FullName ?? "—",
            emps.Count(e => e.TeamId == t.Id), t.IsActive)).ToList();
    }

    public async Task<OperationResult<Team>> SaveAsync(Actor actor, int id, string? name, int? managerEmployeeId, string? note,
        CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<Team>.Fail("فرق الموظفين من صلاحية المالك أو المدير.", "forbidden");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<Team>.Fail("اسم الفريق مطلوب.", "invalid_name");
        if (managerEmployeeId is int mid && mid > 0 && !await _db.Employees.AnyAsync(e => e.Id == mid, ct))
            return OperationResult<Team>.Fail("المدير المختار غير موجود.", "manager_not_found");

        Team? team = id > 0 ? await _db.Teams.FirstOrDefaultAsync(t => t.Id == id, ct) : null;
        if (id > 0 && team is null) return OperationResult<Team>.Fail("الفريق غير موجود.", "not_found");
        if (team is null)
        {
            team = new Team { CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId, OfficeId = actor.OfficeId };
            _db.Teams.Add(team);
        }
        team.Name = n;
        team.ManagerEmployeeId = managerEmployeeId is > 0 ? managerEmployeeId : null;
        team.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, id > 0 ? "تعديل فريق" : "فريق جديد", "Team", team.Id.ToString(), n);
        await _db.SaveChangesAsync(ct);
        return OperationResult<Team>.Ok(team);
    }

    /// <summary>إلحاق موظف بفريق، أو إخراجه منه بتمرير فريق فارغ.</summary>
    public async Task<OperationResult<Employee>> AssignAsync(Actor actor, int employeeId, int? teamId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<Employee>.Fail("إلحاق الموظفين بالفرق من صلاحية المالك أو المدير.", "forbidden");
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (emp is null) return OperationResult<Employee>.Fail("الموظف غير موجود.", "not_found");
        if (teamId is int tid && tid > 0 && !await _db.Teams.AnyAsync(t => t.Id == tid, ct))
            return OperationResult<Employee>.Fail("الفريق غير موجود.", "team_not_found");
        emp.TeamId = teamId is > 0 ? teamId : null;
        await _db.SaveChangesAsync(ct);
        var teamName = emp.TeamId is int tt
            ? await _db.Teams.AsNoTracking().Where(t => t.Id == tt).Select(t => t.Name).FirstOrDefaultAsync(ct)
            : "بلا فريق";
        _audit.Log(actor, "إلحاق موظف بفريق", "Employee", emp.Id.ToString(), $"{emp.FullName} — {teamName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Employee>.Ok(emp);
    }
}
