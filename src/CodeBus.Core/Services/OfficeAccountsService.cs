using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// شجرة حسابات الدخول (طلب المالك ٢٥ ديسمبر): عشرة حسابات «موظف حجز» تحت كل مكتب معتمد،
/// بأسماء «اسم المكتب ١» … «اسم المكتب ١٠». لا يحذف ولا يعطّل شيئًا، ويكمل الناقص فقط،
/// وكلمات المرور يعيّنها المالك من شاشة المستخدمين (تُنشأ هنا بكلمة عشوائية لا تُعرض ولا تُحفظ).
/// </summary>
public sealed class OfficeAccountsService
{
    public const int PerOffice = 10;
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public OfficeAccountsService(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    public sealed record Result(int Created, int Skipped, List<string> Names);

    public sealed record RenameResult(int Renamed, int Skipped, List<string> Conflicts);

    public sealed record OfficeAudit(int OfficeId, string Name, string Code, int Actual, int Target, int Delta);

    /// <summary>جدول الحسابات لكل مكتب: المنشأ الآن مقابل المستهدف (١٠ للعاملة، ٥ للرئيسيين، ٠ لغير العاملة).</summary>
    public async Task<List<OfficeAudit>> AuditAsync(IReadOnlySet<int> approvedWorking, IReadOnlySet<int> mainOffices, CancellationToken ct = default)
    {
        var offices = OfficeOrdering.Sort(await _db.Offices.ToListAsync(ct));
        var users = await _db.Users.ToListAsync(ct);
        var rows = new List<OfficeAudit>();
        foreach (var o in offices)
        {
            var latin = LatinFor(o);
            var actual = users.Count(u => u.OfficeId == o.Id &&
                (u.UserName.StartsWith(o.Code + "-", StringComparison.OrdinalIgnoreCase)
                 || System.Text.RegularExpressions.Regex.IsMatch(u.UserName, "^" + System.Text.RegularExpressions.Regex.Escape(latin) + "[0-9]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)));
            var target = mainOffices.Contains(o.Id) ? 5 : approvedWorking.Contains(o.Id) ? PerOffice : 0;
            rows.Add(new OfficeAudit(o.Id, o.Name, o.Code, actual, target, actual - target));
        }
        return rows;
    }

    /// <summary>يضبط عدد الحسابات لكل مكتب على المستهدف: يحذف الزائد (حسابات التجهيز فقط) وينشئ الناقص.</summary>
    public async Task<OperationResult<(int Deleted, int Created)>> EnforceTargetsAsync(
        IReadOnlySet<int> approvedWorking, IReadOnlySet<int> mainOffices, Actor actor, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<(int, int)>.Fail("من صلاحية المالك فقط.", "forbidden");

        var offices = await _db.Offices.ToListAsync(ct);
        var users = await _db.Users.ToListAsync(ct);
        var deleted = 0;

        foreach (var o in offices)
        {
            var prefix = o.Code + "-";
            var target = mainOffices.Contains(o.Id) ? 5 : approvedWorking.Contains(o.Id) ? PerOffice : 0;
            var mine = users.Where(u => u.OfficeId == o.Id && u.UserName.StartsWith(prefix))
                            .OrderBy(u => u.UserName.Length).ThenBy(u => u.UserName).ToList();
            if (mine.Count <= target) continue;
            // نحذف من الأعلى رقمًا حتى يبقى الأوائل (…-1 …-target).
            var extra = mine.Skip(target).ToList();
            _db.Users.RemoveRange(extra);
            deleted += extra.Count;
        }
        if (deleted > 0) await _db.SaveChangesAsync(ct);

        // إنشاء الناقص
        var created = 0;
        var fresh = await _db.Users.Select(u => u.UserName).ToListAsync(ct);
        var taken = new HashSet<string>(fresh, StringComparer.OrdinalIgnoreCase);
        foreach (var o in offices)
        {
            var prefix = o.Code + "-";
            var target = mainOffices.Contains(o.Id) ? 5 : approvedWorking.Contains(o.Id) ? PerOffice : 0;
            if (target == 0) continue;
            var have = taken.Count(n => n.StartsWith(prefix));
            for (var n = have + 1; n <= target; n++)
            {
                var userName = prefix + n;
                if (!taken.Add(userName)) continue;
                _db.Users.Add(new AppUser
                {
                    UserName = userName, FullName = $"{o.Name} {ArabicNumber(n)}", Role = Role.BookingClerk,
                    OfficeId = o.Id, IsActive = true,
                    PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N") + "Aa1!"),
                    CreatedAtUtc = _clock.UtcNow
                });
                created++;
            }
        }
        if (created > 0) await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "ضبط أعداد حسابات المكاتب", "Users", $"{created}", $"حُذف {deleted} · أُنشئ {created}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<(int, int)>.Ok((deleted, created));
    }

    /// <summary>الأسماء اللاتينية المعتمدة لكل مكتب (قرار المالك ٢٥ ديسمبر).</summary>
    public static readonly Dictionary<string, string> LatinNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["سوهاج"] = "sohag", ["المراغة"] = "maragha", ["جهينة"] = "gehana", ["طهطا"] = "tahta",
        ["شطورة"] = "shatora", ["طما"] = "tama", ["صدفا"] = "sadafa", ["كردوس"] = "kardos",
        ["المرج"] = "elmarg", ["الترعة"] = "eltoraa", ["رمسيس"] = "ramses", ["الجيزة"] = "gizah",
        ["جسر السويس"] = "gesr-elsuez", ["منشية ناصر"] = "mensha-nasr",
        ["مكتب الصعيد الرئيسي"] = "said-main", ["مكتب القاهرة الرئيسي"] = "cairo-main"
    };

    /// <summary>اسم لاتيني للمكتب: من القائمة المعتمدة باسمه، وإلا رمزه بحروف صغيرة.</summary>
    public static string LatinFor(Office office)
    {
        foreach (var kv in LatinNames)
            if (office.Name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return office.Code.ToLowerInvariant();
    }

    /// <summary>يعيد تسمية أسماء الدخول إلى «اللاتيني+الرقم» (shatora3). تعديل لا حذف.</summary>
    public async Task<OperationResult<RenameResult>> RenameToLatinAsync(Actor actor, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult<RenameResult>.Fail("من صلاحية المالك فقط.", "forbidden");

        var users = await _db.Users.ToListAsync(ct);
        var taken = new HashSet<string>(users.Select(u => u.UserName), StringComparer.OrdinalIgnoreCase);
        var offices = await _db.Offices.ToListAsync(ct);
        var renamed = 0;
        var skipped = 0;
        var conflicts = new List<string>();

        foreach (var office in offices)
        {
            var latin = LatinFor(office);
            var prefix = office.Code + "-";
            var mine = users.Where(u => u.OfficeId == office.Id && u.UserName.StartsWith(prefix)).ToList();
            foreach (var u in mine)
            {
                var suffix = u.UserName[prefix.Length..];
                if (!int.TryParse(suffix, out var n)) { skipped++; continue; }
                var target = latin + n;
                if (string.Equals(u.UserName, target, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
                if (taken.Contains(target)) { conflicts.Add($"{u.UserName} → {target}"); skipped++; continue; }
                taken.Remove(u.UserName);
                taken.Add(target);
                u.UserName = target;
                renamed++;
            }
        }

        if (renamed > 0)
        {
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "إعادة تسمية أسماء الدخول", "Users", renamed.ToString(), $"أسماء لاتينية معتمدة · {renamed} حسابًا");
            await _db.SaveChangesAsync(ct);
        }
        return OperationResult<RenameResult>.Ok(new RenameResult(renamed, skipped, conflicts));
    }

    public static string ArabicNumber(int n) => n switch
    {
        1 => "١", 2 => "٢", 3 => "٣", 4 => "٤", 5 => "٥",
        6 => "٦", 7 => "٧", 8 => "٨", 9 => "٩", 10 => "١٠",
        _ => n.ToString()
    };

    public async Task<OperationResult<Result>> ProvisionAsync(IReadOnlyCollection<int> officeIds, Actor actor, CancellationToken ct = default)
        => await ProvisionAsync(officeIds.ToDictionary(id => id, _ => PerOffice), actor, ct);

    /// <summary>إنشاء عدد محدَّد من الحسابات لكل مكتب (المكتبان الرئيسيان ٥، والعاملة ١٠).</summary>
    public async Task<OperationResult<Result>> ProvisionAsync(IReadOnlyDictionary<int, int> counts, Actor actor, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<Result>.Fail("إنشاء حسابات المكاتب من صلاحية المالك فقط.", "forbidden");

        var offices = await _db.Offices.Where(o => counts.Keys.Contains(o.Id)).ToListAsync(ct);
        var existing = await _db.Users.Select(u => u.UserName).ToListAsync(ct);
        var taken = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        var created = new List<AppUser>();
        var names = new List<string>();
        var skipped = 0;
        foreach (var office in offices)
        {
            var target = counts.TryGetValue(office.Id, out var c) ? c : PerOffice;
            for (var n = 1; n <= target; n++)
            {
                var userName = $"{office.Code}-{n}";
                if (!taken.Add(userName)) { skipped++; continue; }
                created.Add(new AppUser
                {
                    UserName = userName,
                    FullName = $"{office.Name} {ArabicNumber(n)}",
                    Role = Role.BookingClerk,
                    OfficeId = office.Id,
                    IsActive = true,
                    PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N") + "Aa1!"),
                    CreatedAtUtc = _clock.UtcNow
                });
                names.Add($"{userName} — {office.Name} {ArabicNumber(n)}");
            }
        }

        if (created.Count > 0)
        {
            _db.Users.AddRange(created);
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "provision-office-accounts", "Users", $"{created.Count}", $"حسابات مكاتب: {offices.Count} مكتبًا");
            await _db.SaveChangesAsync(ct);
        }

        return OperationResult<Result>.Ok(new Result(created.Count, skipped, names));
    }
}
