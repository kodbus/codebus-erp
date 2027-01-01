using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// صلاحيات على مستوى البيانات: نطاق مكاتب لكل مستخدم + تجاوزات فردية على مصفوفة الصلاحيات.
/// القواعد: المالك فوق الجميع ولا تُسحب منه صلاحية · من يغيّر هو المالك وحده ·
/// لا يمنح أحد نفسه صلاحية · التغيير يُسجَّل في سجل التدقيق · سحب صلاحية لا يحذف بيانات.
/// </summary>
public sealed class PermissionService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public PermissionService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record Row(int UserId, string UserName, string FullName, Role Role, bool IsActive,
        string Offices, IReadOnlyList<Capability> Grants, IReadOnlyList<Capability> Denies);

    public static IReadOnlyList<Capability> ParseOverrides(string? raw, char sign)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<Capability>();
        var list = new List<Capability>();
        foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = part.Trim();
            if (p.Length < 2 || p[0] != sign) continue;
            if (Enum.TryParse<Capability>(p[1..], true, out var cap)) list.Add(cap);
        }
        return list;
    }

    /// <summary>الصلاحيات الفعلية: مصفوفة الدور، ناقص المنسوخ، زائد الممنوح. والمالك كل شيء دائمًا.</summary>
    public static IReadOnlyList<Capability> Effective(Role role, string? overrides)
    {
        if (role == Role.Owner) return Enum.GetValues<Capability>();
        var grants = ParseOverrides(overrides, '+');
        var denies = ParseOverrides(overrides, '-');
        var result = Permissions.For(role).Where(c => !denies.Contains(c)).ToList();
        foreach (var g in grants.Where(g => !result.Contains(g))) result.Add(g);
        return result;
    }

    public static bool Can(Role role, string? overrides, Capability capability)
    {
        if (role == Role.Owner) return true;
        if (ParseOverrides(overrides, '-').Contains(capability)) return false;
        if (ParseOverrides(overrides, '+').Contains(capability)) return true;
        return Permissions.Has(role, capability);
    }

    public async Task<IReadOnlyList<Row>> ListAsync(CancellationToken ct = default)
    {
        var users = await _db.Users.AsNoTracking().OrderBy(u => u.Role).ThenBy(u => u.UserName).ToListAsync(ct);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        string OfficesText(string? scope)
        {
            if (string.IsNullOrWhiteSpace(scope)) return "حسب الدور";
            var ids = scope.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).Where(n => n > 0).ToList();
            if (ids.Count == 0) return "حسب الدور";
            var names = offices.Where(o => ids.Contains(o.Id)).Select(o => o.Name).ToList();
            return names.Count == 0 ? "حسب الدور" : string.Join(" · ", names);
        }
        return users.Select(u => new Row(u.Id, u.UserName, u.FullName, u.Role, u.IsActive,
            OfficesText(u.OfficeScope),
            ParseOverrides(u.PermOverrides, '+'), ParseOverrides(u.PermOverrides, '-'))).ToList();
    }

    public sealed record SaveResult(bool Ok, string Message);

    /// <summary>ربط سجل سائق أو مشرف بحساب مستخدم — لتظهر «رحلاتي» في يوميته. الربط إداري (مالك/مدير).</summary>
    public async Task<SaveResult> LinkAccountAsync(Actor actor, string kind, int recordId, int? userId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return new SaveResult(false, "ربط الحسابات من صلاحية المالك أو المدير.");
        if (kind != "driver" && kind != "supervisor") return new SaveResult(false, "نوع غير معروف.");

        if (kind == "driver")
        {
            var d = await _db.Drivers.FirstOrDefaultAsync(x => x.Id == recordId, ct);
            if (d is null) return new SaveResult(false, "السائق غير موجود.");
            if (userId is int u && await _db.Users.AllAsync(x => x.Id != u, ct)) return new SaveResult(false, "المستخدم غير موجود.");
            d.UserId = userId is > 0 ? userId : null;
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "ربط حساب بسائق", "Driver", d.Id.ToString(), $"{d.FullName} → مستخدم {userId?.ToString() ?? "بلا"}");
        }
        else
        {
            var s = await _db.Supervisors.FirstOrDefaultAsync(x => x.Id == recordId, ct);
            if (s is null) return new SaveResult(false, "المشرف غير موجود.");
            if (userId is int u && await _db.Users.AllAsync(x => x.Id != u, ct)) return new SaveResult(false, "المستخدم غير موجود.");
            s.UserId = userId is > 0 ? userId : null;
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "ربط حساب بمشرف", "Supervisor", s.Id.ToString(), $"{s.FullName} → مستخدم {userId?.ToString() ?? "بلا"}");
        }
        await _db.SaveChangesAsync(ct);
        return new SaveResult(true, "حُفظ الربط. تظهر له رحلاته في «يوميتي».");
    }

    /// <summary>حفظ نطاق المكاتب والتجاوزات — للمالك وحده، ولا يمسّ المالك.</summary>
    public async Task<SaveResult> SaveAsync(Actor actor, int userId, string? officeScope, string? grants, string? denies, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return new SaveResult(false, "تغيير الصلاحيات من صلاحية المالك وحده.");
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return new SaveResult(false, "المستخدم غير موجود.");
        if (user.Role == Role.Owner) return new SaveResult(false, "صلاحيات المالك ثابتة ولا يمكن تغييرها من هنا.");
        if (user.Id == actor.UserId) return new SaveResult(false, "لا يمنح أحد نفسه صلاحية ولا يغيّر نطاقه.");

        var before = $"مكاتب: {user.OfficeScope ?? "حسب الدور"} · تجاوزات: {user.PermOverrides ?? "لا شيء"}";

        var scopeIds = (officeScope ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
        var cleanGrants = (grants ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => Enum.TryParse<Capability>(x.Trim(), true, out var c) ? (Capability?)c : null)
            .Where(c => c is not null).Select(c => "+" + c!.Value).ToList();
        var cleanDenies = (denies ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => Enum.TryParse<Capability>(x.Trim(), true, out var c) ? (Capability?)c : null)
            .Where(c => c is not null).Select(c => "-" + c!.Value).ToList();
        var merged = cleanGrants.Concat(cleanDenies.Where(d => !cleanGrants.Contains("+" + d[1..]))).ToList();

        user.OfficeScope = scopeIds.Count > 0 ? string.Join(",", scopeIds) : null;
        user.PermOverrides = merged.Count > 0 ? string.Join(",", merged) : null;
        await _db.SaveChangesAsync(ct);

        var after = $"مكاتب: {user.OfficeScope ?? "حسب الدور"} · تجاوزات: {user.PermOverrides ?? "لا شيء"}";
        _audit.Log(actor, "تعديل صلاحيات مستخدم", "AppUser", user.Id.ToString(), $"{user.UserName} — قبل: {before} — بعد: {after}");
        await _db.SaveChangesAsync(ct);
        return new SaveResult(true, "حُفظت الصلاحيات وسُجّلت في سجل التدقيق.");
    }
}
