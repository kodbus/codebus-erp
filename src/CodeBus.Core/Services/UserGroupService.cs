using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// مجموعات المستخدمين بنطاق مكاتب (أمر المالك ٢٥ ديسمبر): مجموعة لها مكاتب، ومن يُضاف إليها
/// يعمل على مكاتب المجموعة فقط. لا تغيير في صلاحيات الأدوار، ولا حذف — تعطيل فقط.
/// </summary>
public sealed class UserGroupService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public UserGroupService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record Group(int Id, string Name, bool IsActive, int OfficeCount, int MemberCount);
    public sealed record Member(int UserId, string UserName, string FullName, Role Role, bool IsActive);

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS UserGroups (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Name TEXT NOT NULL DEFAULT '',
  IsActive INTEGER NOT NULL DEFAULT 1,
  CreatedAtUtc TEXT NOT NULL DEFAULT '');", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS UserGroupOffices (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  GroupId INTEGER NOT NULL,
  OfficeId INTEGER NOT NULL);", ct);
        try { await _db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN \"GroupId\" INTEGER NULL;", ct); } catch { }
    }

    public async Task<IReadOnlyList<Group>> ListAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var conn = _db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT g.Id, g.Name, g.IsActive,
 (SELECT COUNT(*) FROM UserGroupOffices o WHERE o.GroupId = g.Id),
 (SELECT COUNT(*) FROM Users u WHERE u.GroupId = g.Id)
 FROM UserGroups g ORDER BY g.IsActive DESC, g.Name";
        var list = new List<Group>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Group(Convert.ToInt32(r[0]), r[1] as string ?? "", Convert.ToInt32(r[2]) == 1,
                Convert.ToInt32(r[3]), Convert.ToInt32(r[4])));
        return list;
    }

    public async Task<OperationResult<int>> CreateAsync(Actor actor, string? name, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<int>.Fail("إدارة المجموعات من صلاحية المالك.", "forbidden");
        var n = (name ?? "").Trim();
        if (n.Length < 2) return OperationResult<int>.Fail("اسم المجموعة مطلوب.", "invalid_name");
        var exists = await _db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS \"Value\" FROM UserGroups WHERE Name = {0}", n).FirstAsync(ct);
        if (exists > 0) return OperationResult<int>.Fail("اسم المجموعة مستخدم بالفعل.", "duplicate");

        await _db.Database.ExecuteSqlRawAsync(
            "INSERT INTO UserGroups (Name, IsActive, CreatedAtUtc) VALUES ({0}, 1, {1})", n, _clock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss"));
        var id = await _db.Database.SqlQueryRaw<int>("SELECT MAX(Id) AS \"Value\" FROM UserGroups").FirstAsync(ct);
        _audit.Log(actor, "إنشاء مجموعة مستخدمين", "UserGroup", id.ToString(), n);
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(id);
    }

    public async Task<OperationResult> SetActiveAsync(Actor actor, int groupId, bool active, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المجموعات من صلاحية المالك.", "forbidden");
        await _db.Database.ExecuteSqlRawAsync("UPDATE UserGroups SET IsActive = {0} WHERE Id = {1}", active ? 1 : 0, groupId);
        _audit.Log(actor, active ? "تنشيط مجموعة مستخدمين" : "تعطيل مجموعة مستخدمين", "UserGroup", groupId.ToString(), "");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> AddOfficeAsync(Actor actor, int groupId, int officeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المجموعات من صلاحية المالك.", "forbidden");
        var dup = await _db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS \"Value\" FROM UserGroupOffices WHERE GroupId = {0} AND OfficeId = {1}", groupId, officeId).FirstAsync(ct);
        if (dup > 0) return OperationResult.Fail("هذا المكتب مضاف للمجموعة بالفعل.", "duplicate");
        await _db.Database.ExecuteSqlRawAsync("INSERT INTO UserGroupOffices (GroupId, OfficeId) VALUES ({0}, {1})", groupId, officeId);
        var officeName = await _db.Offices.AsNoTracking().Where(o => o.Id == officeId).Select(o => o.Name).FirstOrDefaultAsync(ct) ?? "";
        _audit.Log(actor, "إضافة مكتب لمجموعة", "UserGroup", groupId.ToString(), officeName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> RemoveOfficeAsync(Actor actor, int groupId, int officeId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المجموعات من صلاحية المالك.", "forbidden");
        await _db.Database.ExecuteSqlRawAsync("DELETE FROM UserGroupOffices WHERE GroupId = {0} AND OfficeId = {1}", groupId, officeId);
        _audit.Log(actor, "إزالة مكتب من مجموعة", "UserGroup", groupId.ToString(), officeId.ToString());
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> AssignUserAsync(Actor actor, int groupId, int userId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المجموعات من صلاحية المالك.", "forbidden");
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        if (user.Role == Role.Owner) return OperationResult.Fail("حساب المالك لا يُقيَّد بمجموعة.", "owner_not_allowed");
        await _db.Database.ExecuteSqlRawAsync("UPDATE Users SET GroupId = {0} WHERE Id = {1}", groupId, userId);
        _audit.Log(actor, "إضافة مستخدم لمجموعة", "UserGroup", groupId.ToString(), user.UserName);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> RemoveUserAsync(Actor actor, int userId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المجموعات من صلاحية المالك.", "forbidden");
        await _db.Database.ExecuteSqlRawAsync("UPDATE Users SET GroupId = NULL WHERE Id = {0}", userId);
        _audit.Log(actor, "إزالة مستخدم من مجموعة", "UserGroup", userId.ToString(), "");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>مكاتب المجموعة النشطة للمستخدم — تُستخدم لتحديد نطاق المكاتب في الطلب.</summary>
    public static async Task<int[]> ScopeForUserAsync(CodeBusDbContext db, int userId, CancellationToken ct = default)
    {
        try
        {
            var rows = await db.Database.SqlQueryRaw<int>(@"
SELECT o.OfficeId AS ""Value"" FROM UserGroupOffices o
JOIN UserGroups g ON g.Id = o.GroupId
JOIN Users u ON u.GroupId = g.Id
WHERE u.Id = {0} AND g.IsActive = 1", userId).ToListAsync(ct);
            return rows.Where(x => x > 0).Distinct().ToArray();
        }
        catch
        {
            return Array.Empty<int>();
        }
    }

    public async Task<IReadOnlyList<(int OfficeId, string OfficeName)>> GroupOfficesAsync(int groupId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var rows = await _db.Database.SqlQueryRaw<int>(
            "SELECT OfficeId AS \"Value\" FROM UserGroupOffices WHERE GroupId = {0}", groupId).ToListAsync(ct);
        var names = await _db.Offices.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        return rows.Select(id => (id, names.GetValueOrDefault(id, ""))).OrderBy(x => x.Item2).ToList();
    }

    public async Task<IReadOnlyList<Member>> GroupMembersAsync(int groupId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        return await _db.Users.AsNoTracking()
            .Where(u => EF.Property<int?>(u, "GroupId") == groupId)
            .OrderBy(u => u.FullName)
            .Select(u => new Member(u.Id, u.UserName, u.FullName, u.Role, u.IsActive))
            .ToListAsync(ct);
    }
}
