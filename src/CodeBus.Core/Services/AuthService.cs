using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>المصادقة وإدارة المستخدمين. كلمات المرور يضعها المالك، وحساب المالك محمي.</summary>
public class AuthService
{
    private const int MinPasswordLength = CodeBus.Core.Security.PasswordPolicy.MinLength;

    /// <summary>الحماية (١): بعد هذا العدد من المحاولات الفاشلة يُقفل الحساب مؤقتًا.</summary>
    public const int MaxFailedAttempts = 5;

    /// <summary>الحماية (١): مدة القفل بالدقائق.</summary>
    public const int LockoutMinutes = 15;
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public AuthService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>يقيّد محاولة دخول في سجل الدخولات (بند الحماية ٤). لا يُكتب أي جزء من كلمة المرور.</summary>
    private void RecordLogin(AppUser? user, string typedName, string outcome, bool success, string? machine, string? ip)
    {
        _db.LoginAudits.Add(new LoginAudit
        {
            UserId = user?.Id,
            UserName = (user?.UserName ?? typedName ?? string.Empty).Trim(),
            AtUtc = _clock.UtcNow,
            Ip = ip ?? (machine is null ? null : machine.Split('|')[0].Trim()),
            Device = machine,
            Success = success,
            Outcome = outcome
        });
    }

    public async Task<OperationResult<AppUser>> LoginAsync(string userName, string password, string? machine = null, CancellationToken ct = default, string? ip = null)
    {
        var name = (userName ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length == 0 || string.IsNullOrEmpty(password))
            return OperationResult<AppUser>.Fail("أدخل البريد الإلكتروني أو اسم المستخدم وكلمة المرور.", "missing");

        // الدخول باسم المستخدم أو بالبريد الإلكتروني، كلاهما بنفس الحساب.
        var user = await _db.Users.FirstOrDefaultAsync(
            u => u.UserName.ToLower() == name || (u.Email != null && u.Email.ToLower() == name), ct);
        if (user is null)
        {
            RecordLogin(null, name, "اسم غير موجود", false, machine, ip);
            _audit.Log(null, "محاولة دخول فاشلة", "User", null, $"اسم المستخدم المُدخل: {name}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<AppUser>.Fail("البريد الإلكتروني أو اسم المستخدم أو كلمة المرور غير صحيحة.", "bad_credentials");
        }

        // الحماية (١): الحساب المقفل يُرفض قبل التحقق من كلمة المرور.
        if (user.IsLockedNow(_clock.UtcNow))
        {
            var minutes = (int)Math.Ceiling((user.LockedUntilUtc!.Value - _clock.UtcNow).TotalMinutes);
            RecordLogin(user, name, "حساب مقفل", false, machine, ip);
            _audit.Log(null, "محاولة دخول على حساب مقفل", "User", user.Id.ToString(),
                $"{user.UserName} — مقفل حتى {user.LockedUntilUtc.Value:yyyy-MM-dd HH:mm} UTC (باقي {minutes} دقيقة)");
            await _db.SaveChangesAsync(ct);
            return OperationResult<AppUser>.Fail(
                $"الحساب مقفل مؤقتًا بسبب تكرار كلمة مرور خاطئة. حاول بعد {minutes} دقيقة، أو اطلب من المالك فتح القفل.", "locked");
        }

        if (!PasswordHasher.Verify(password, user.PasswordHash))
        {
            user.FailedLoginCount += 1;
            if (user.FailedLoginCount >= MaxFailedAttempts)
            {
                user.LockedUntilUtc = _clock.UtcNow.AddMinutes(LockoutMinutes);
                user.FailedLoginCount = 0;
                RecordLogin(user, name, "قفل بعد محاولات", false, machine, ip);
                _audit.Log(null, "قفل حساب", "User", user.Id.ToString(),
                    $"{user.UserName}: {MaxFailedAttempts} محاولات فاشلة متتالية ⇒ قفل {LockoutMinutes} دقيقة");
                await _db.SaveChangesAsync(ct);
                return OperationResult<AppUser>.Fail(
                    $"تم قفل الحساب {LockoutMinutes} دقيقة بعد {MaxFailedAttempts} محاولات فاشلة. إن لم تكن أنت، اطلب من المالك فتح القفل.", "locked");
            }
            RecordLogin(user, name, "كلمة خاطئة", false, machine, ip);
            _audit.Log(null, "محاولة دخول فاشلة", "User", user.Id.ToString(),
                $"{user.UserName} — محاولة {user.FailedLoginCount} من {MaxFailedAttempts}");
            await _db.SaveChangesAsync(ct);
            return OperationResult<AppUser>.Fail("البريد الإلكتروني أو اسم المستخدم أو كلمة المرور غير صحيحة.", "bad_credentials");
        }

        if (!user.IsActive)
        {
            RecordLogin(user, name, "حساب معطّل", false, machine, ip);
            await _db.SaveChangesAsync(ct);
            return OperationResult<AppUser>.Fail("هذا الحساب معطّل. راجع المالك.", "inactive");
        }

        // الدخول الناجح يصفّر العدّاد ويفك القفل.
        user.FailedLoginCount = 0;
        user.LockedUntilUtc = null;
        user.LastLoginAtUtc = _clock.UtcNow;
        RecordLogin(user, name, "نجاح", true, machine, ip);
        _audit.Log(new Actor(user.Id, user.UserName, user.Role, machine), "تسجيل دخول", "User", user.Id.ToString(), $"دخول {user.FullName} بدور {user.Role.Ar()}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<AppUser>.Ok(user);
    }

    public async Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct = default)
        => await _db.Users.OrderBy(u => u.Id).ToListAsync(ct);

    public async Task<OperationResult<AppUser>> CreateUserAsync(Actor actor, CreateUserRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult<AppUser>.Fail("إدارة المستخدمين من صلاحية المالك فقط.", "forbidden");

        var userName = (request.UserName ?? string.Empty).Trim().ToLowerInvariant();
        var fullName = (request.FullName ?? string.Empty).Trim();

        if (userName.Length < 3)
            return OperationResult<AppUser>.Fail("اسم المستخدم مطلوب (٣ أحرف على الأقل، بالحروف اللاتينية أو الأرقام).", "invalid_username");
        if (userName.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '_' or '-')))
            return OperationResult<AppUser>.Fail("اسم المستخدم يقبل الحروف والأرقام والنقطة والشرطة فقط.", "invalid_username");
        if (fullName.Length < 3)
            return OperationResult<AppUser>.Fail("الاسم الكامل مطلوب.", "invalid_name");
        // حماية المالك تُفحص قبل قوة كلمة المرور: هي القاعدة الأولى، ولا يُقال «كلمة ضعيفة» لمن لا يجوز إنشاؤه أصلًا.
        if (request.Role == Role.Owner)
            return OperationResult<AppUser>.Fail("لا يمكن إنشاء حساب مالك آخر. المالك واحد ومحمي.", "owner_protected");
        var password = request.Password ?? string.Empty;
        // كلمة المرور اختيارية عند الإنشاء: الحساب بلا كلمة مرور لا يستطيع الدخول حتى يضع المالك كلمته من شاشة المستخدمين.
        if (password.Length > 0)
        {
            var pol = CodeBus.Core.Security.PasswordPolicy.Validate(password);
            if (!pol.Ok) return OperationResult<AppUser>.Fail(pol.Error!, "weak_password");
        }
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (email.Length > 0)
        {
            if (!email.Contains('@') || email.Length < 6)
                return OperationResult<AppUser>.Fail("البريد الإلكتروني غير صحيح.", "invalid_email");
            if (await _db.Users.AnyAsync(u => u.Email != null && u.Email.ToLower() == email, ct))
                return OperationResult<AppUser>.Fail("هذا البريد مستخدم بالفعل لحساب آخر.", "duplicate_email");
        }
        if (await _db.Users.AnyAsync(u => u.UserName.ToLower() == userName, ct))
            return OperationResult<AppUser>.Fail("اسم المستخدم مستخدم بالفعل، اختر اسمًا آخر.", "duplicate_username");
        if (request.OfficeId is null)
            return OperationResult<AppUser>.Fail("اختر مكتب المستخدم.", "office_required");
        if (!await _db.Offices.AnyAsync(o => o.Id == request.OfficeId, ct))
            return OperationResult<AppUser>.Fail("المكتب غير موجود.", "office_not_found");

        var user = new AppUser
        {
            UserName = userName,
            FullName = fullName,
            PasswordHash = password.Length == 0 ? string.Empty : PasswordHasher.Hash(password),
            Role = request.Role,
            Email = email.Length == 0 ? null : email,
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow,
            CreatedByUserId = actor.UserId,
            OfficeId = request.OfficeId
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إنشاء مستخدم", "User", user.Id.ToString(), $"إنشاء {user.FullName} ({user.UserName}) بدور {user.Role.Ar()}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<AppUser>.Ok(user);
    }

    public async Task<OperationResult> SetPasswordAsync(Actor actor, int userId, string newPassword, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("تغيير كلمات مرور الآخرين من صلاحية المالك فقط.", "forbidden");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        // حساب المالك المحمي: كلمة مروره يضعها هو نفسه فقط، لا أحد غيره.
        if (CodeBus.Core.Security.OwnerGuard.IsProtected(user) && actor.UserId != user.Id)
            return OperationResult.Fail("حساب المالك محمي: كلمة مروره يغيّرها المالك بنفسه من شاشته.", "owner_protected");
        var policy = CodeBus.Core.Security.PasswordPolicy.Validate(newPassword);
        if (!policy.Ok) return OperationResult.Fail(policy.Error!, "weak_password");

        user.PasswordHash = PasswordHasher.Hash(newPassword!);
        // الحماية (٢٦ ديسمبر): كلمة يضعها المالك للحساب تُلزم الموظف بتغييرها لنفسه في أول دخول.
        // حساب المالك نفسه لا يُلزم (هو من يضعها).
        if (!CodeBus.Core.Security.OwnerGuard.IsProtected(user) && actor.UserId != user.Id)
            user.MustChangePassword = true;
        // الحماية (١): كلمة مرور جديدة يضعها المالك تفتح القفل أيضًا.
        user.FailedLoginCount = 0;
        user.LockedUntilUtc = null;
        _audit.Log(actor, "تغيير كلمة مرور", "User", user.Id.ToString(), $"تغيير كلمة مرور {user.UserName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>الحماية (١): فتح قفل حساب من المالك قبل انتهاء المدة.</summary>
    public async Task<OperationResult> UnlockAsync(Actor actor, int userId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("فتح قفل الحسابات من صلاحية المالك فقط.", "forbidden");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        if (!user.LockedUntilUtc.HasValue && user.FailedLoginCount == 0)
            return OperationResult.Fail("هذا الحساب غير مقفل أصلًا.", "not_locked");

        user.LockedUntilUtc = null;
        user.FailedLoginCount = 0;
        _audit.Log(actor, "فتح قفل حساب", "User", user.Id.ToString(), $"فتح قفل {user.UserName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> SetActiveAsync(Actor actor, int userId, bool active, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المستخدمين من صلاحية المالك فقط.", "forbidden");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        // حماية بالبريد أيضًا، فلا يعتمد الأمر على حقل الدور وحده.
        if (user.IsOwner || CodeBus.Core.Security.OwnerGuard.IsProtected(user))
            return OperationResult.Fail("حساب المالك محمي: لا يُعطّل ولا يُحذف.", "owner_protected");

        user.IsActive = active;
        _audit.Log(actor, active ? "تنشيط مستخدم" : "تعطيل مستخدم", "User", user.Id.ToString(), $"{user.UserName} → {(active ? "نشط" : "معطّل")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> ChangeOwnPasswordAsync(Actor actor, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        if (!PasswordHasher.Verify(currentPassword ?? string.Empty, user.PasswordHash))
            return OperationResult.Fail("كلمة المرور الحالية غير صحيحة.", "bad_password");
        if ((newPassword ?? string.Empty).Length < MinPasswordLength)
            return OperationResult.Fail($"كلمة المرور الجديدة يجب ألا تقل عن {MinPasswordLength} أحرف.", "weak_password");

        user.PasswordHash = PasswordHasher.Hash(newPassword!);
        user.MustChangePassword = false;   // غيّرها بنفسه، فلا إلزام بعد اليوم.
        _audit.Log(actor, "تغيير كلمة مروره", "User", user.Id.ToString(), "تغيير كلمة المرور من داخل الحساب");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// أمر المالك ٣١ ديسمبر: تغيير كلمة مرور المالك من شاشته الخاصة.
    /// يتحقق أن الحساب الحالي هو المالك نفسه، ويطلب الكلمة الحالية، ويقيّد الطول،
    /// ويسجّل سطرًا في سجل التدقيق (من ومتى) **بلا كلمة المرور**.
    /// </summary>
    public async Task<OperationResult> ChangeOwnerPasswordAsync(Actor actor, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult.Fail("هذه الشاشة للمالك وحده.", "forbidden");
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        if (!user.IsOwner && !CodeBus.Core.Security.OwnerGuard.IsProtected(user))
            return OperationResult.Fail("الحساب الحالي ليس حساب المالك.", "not_owner");
        if (!PasswordHasher.Verify(currentPassword ?? string.Empty, user.PasswordHash))
            return OperationResult.Fail("كلمة المرور الحالية غير صحيحة.", "bad_password");
        if ((newPassword ?? string.Empty).Length < MinPasswordLength)
            return OperationResult.Fail($"كلمة المرور الجديدة يجب ألا تقل عن {MinPasswordLength} أحرف.", "weak_password");
        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            return OperationResult.Fail("كلمة المرور الجديدة يجب أن تختلف عن الحالية.", "same_password");

        user.PasswordHash = PasswordHasher.Hash(newPassword!);
        user.MustChangePassword = false;
        _audit.Log(actor, "تغيير كلمة مرور المالك", "User", user.Id.ToString(), "تغيير كلمة مرور حساب المالك من شاشته الخاصة");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<AppUser?> FindByIdAsync(int id, CancellationToken ct = default)
        => await _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);

    /// <summary>
    /// تحديث رقم هاتف المستخدم وحده (أمر المالك ٣٠ ديسمبر): لا يغيّر الدور ولا المكتب ولا كلمة المرور.
    /// مسموح للمالك وحده، ويشمل حساب المالك نفسه لأن الرقم بيانات تواصل لا صلاحية —
    /// ولهذا لا يمرّ من الحماية التي تمنع تعديل دور المالك أو مكتبه.
    /// </summary>
    public async Task<OperationResult> UpdateUserPhoneAsync(Actor actor, int userId, string? phone, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المستخدمين من صلاحية المالك فقط.", "forbidden");
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");

        var raw = (phone ?? string.Empty).Trim();
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (raw.Length > 0 && (digits.Length < 8 || digits.Length > 15))
            return OperationResult.Fail("رقم الهاتف غير صحيح — من ٨ إلى ١٥ رقمًا.", "invalid_phone");

        var old = user.Phone;
        user.Phone = raw.Length == 0 ? null : raw;
        _audit.Log(actor, "تحديث رقم هاتف مستخدم", "User", user.Id.ToString(),
            $"{user.UserName}: {(string.IsNullOrWhiteSpace(old) ? "—" : old)} ← {(string.IsNullOrWhiteSpace(user.Phone) ? "—" : user.Phone)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateUserAsync(Actor actor, int userId, string fullName, string? phone, Role role, int? officeId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageUsers))
            return OperationResult.Fail("إدارة المستخدمين من صلاحية المالك فقط.", "forbidden");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return OperationResult.Fail("المستخدم غير موجود.", "not_found");
        if (user.IsOwner) return OperationResult.Fail("حساب المالك محمي: لا يُعدّل دوره ولا مكتبه.", "owner_protected");
        if (role == Role.Owner) return OperationResult.Fail("لا يمكن منح دور المالك.", "owner_protected");

        var name = (fullName ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult.Fail("الاسم الكامل مطلوب.", "invalid_name");
        if (officeId is null) return OperationResult.Fail("اختر مكتب المستخدم.", "office_required");
        if (!await _db.Offices.AnyAsync(o => o.Id == officeId, ct))
            return OperationResult.Fail("المكتب غير موجود.", "office_not_found");

        var oldRole = user.Role;
        var oldOfficeId = user.OfficeId;
        var movedOffice = oldOfficeId != officeId;
        var roleChanged = oldRole != role;
        user.FullName = name;
        user.Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        user.Role = role;
        user.OfficeId = officeId;

        // بند «تسجيل تغيير الصلاحيات»: يُسجَّل الدور القديم والجديد معًا، ومن نقله ومن أي مكتب إلى أي مكتب،
        // حتى يقرأ المالك في سجل التدقيق ما كان وما صار، لا الحالة الأخيرة وحدها.
        var change = roleChanged
            ? "الدور: " + oldRole.Ar() + " ← " + role.Ar()
            : "الدور بلا تغيير: " + role.Ar();
        if (movedOffice)
        {
            var offices = await _db.Offices.AsNoTracking()
                .Where(o => o.Id == oldOfficeId || o.Id == officeId)
                .Select(o => new { o.Id, o.Name }).ToListAsync(ct);
            string Name(int? id) => id is null ? "بلا مكتب"
                : offices.FirstOrDefault(o => o.Id == id)?.Name ?? ("مكتب " + id);
            change += " - النقل: " + Name(oldOfficeId) + " ← " + Name(officeId);
        }
        _audit.Log(actor, "تعديل مستخدم", "User", user.Id.ToString(),
            "تعديل " + user.UserName + " - " + change);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
