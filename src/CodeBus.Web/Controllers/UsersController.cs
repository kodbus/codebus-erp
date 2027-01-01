using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
[RequireCapability(Capability.ManageUsers)]
public class UsersController : Controller
{
    private readonly AuthService _auth;
    private readonly OfficeService _offices;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly AuditService _audit;

    public UsersController(AuthService auth, OfficeService offices, SettingsService settings,
        CodeBus.Core.Data.CodeBusDbContext db, AuditService audit)
    {
        _auth = auth;
        _offices = offices;
        _settings = settings;
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// «المتصلون الآن»: من هو داخل البرنامج في هذه اللحظة — للمالك فقط.
    /// الأرقام من تسجيل حقيقي لكل طلب، لا تقدير. تُحدَّث الشاشة نفسها كل دقيقة.
    /// </summary>
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> Online(CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var presence = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.PresenceService>();
        var (people, active) = await presence.ListAsync(ct);
        ViewData["IdleMinutes"] = await presence.IdleMinutesAsync(ct);
        ViewData["ActiveUsers"] = active;
        return View(people);
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpGet]
    public async Task<IActionResult> OnlineJson(CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var presence = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.PresenceService>();
        var (people, active) = await presence.ListAsync(ct);
        var idle = await presence.IdleMinutesAsync(ct);
        return Json(new
        {
            idleMinutes = idle,
            activeUsers = active,
            count = people.Count,
            people = people.Select(p => new
            {
                name = p.FullName,
                user = p.UserName,
                office = p.OfficeName ?? "—",
                role = p.Role.Ar(),
                device = p.DeviceLabel,
                ip = p.Ip ?? "—",
                loginAt = Fmt.DateTime12(p.LoginAtUtc),
                lastSeen = Fmt.DateTime12(p.LastSeenUtc),
                minutesAgo = p.MinutesAgo
            })
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkEmployee(int userId, int? employeeId, int? supervisorId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) { TempData["Error"] = "الحساب غير موجود."; return RedirectToAction(nameof(Index)); }

        // فك أي ربط سابق لنفس الحساب — موظفًا كان أو مشرفًا (أمر main ٢٦ ديسمبر: الربط يشمل سجلات المشرفين).
        var previous = await _db.Employees.Where(e => e.UserId == userId).ToListAsync(ct);
        foreach (var e in previous) e.UserId = null;
        var previousSup = await _db.Supervisors.Where(x => x.UserId == userId).ToListAsync(ct);
        foreach (var x in previousSup) x.UserId = null;

        if (supervisorId is int supId)
        {
            var sup = await _db.Supervisors.FirstOrDefaultAsync(x => x.Id == supId, ct);
            if (sup is null) { TempData["Error"] = "سجل المشرف غير موجود."; return RedirectToAction(nameof(Index)); }
            sup.UserId = userId;
            await _db.SaveChangesAsync(ct);
            _audit.Log(User.ToActor(Machine.Describe(HttpContext)), "ربط حساب بسجل مشرف", "User", user.UserName,
                $"رُبط الحساب {user.UserName} بالمشرف {sup.FullName}");
            TempData["Success"] = $"رُبط الحساب {user.UserName} بالمشرف {sup.FullName}.";
            return RedirectToAction(nameof(Index));
        }

        if (employeeId is int empId)
        {
            var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == empId, ct);
            if (emp is null) { TempData["Error"] = "الموظف غير موجود."; return RedirectToAction(nameof(Index)); }
            emp.UserId = userId;
            _audit.Log(User.ToActor(Machine.Describe(HttpContext)), "ربط حساب بسجل موظف", "User", user.UserName,
                $"رُبط الحساب {user.UserName} بالموظف {emp.FullName}" + (previous.Count > 0 ? $" (فُكّ ربط سابق: {string.Join(", ", previous.Select(x => x.FullName))})" : ""));
            TempData["Success"] = $"رُبط الحساب {user.UserName} بالموظف {emp.FullName}.";
        }
        else
        {
            _audit.Log(User.ToActor(Machine.Describe(HttpContext)), "فك ربط حساب من سجل الموظف", "User", user.UserName,
                $"فُكّ ربط الحساب {user.UserName} من سجله" + (previous.Count > 0 ? $": {string.Join(", ", previous.Select(x => x.FullName))}" : "."));
            TempData["Success"] = "فُكّ الربط.";
        }
        await _db.SaveChangesAsync(ct);
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Index(string? q, int page = 1, CancellationToken ct = default)
    {
        var all = await _settings.AllAsync(ct);
        var agents = new Dictionary<string, (string Kind, decimal Amount)>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in all.Where(x => x.Key.StartsWith("users.agent.", StringComparison.OrdinalIgnoreCase)))
        {
            var parts = kv.Value.Split('|');
            agents[kv.Key["users.agent.".Length..]] = (parts.ElementAtOrDefault(0) ?? "emp",
                decimal.TryParse(parts.ElementAtOrDefault(1), out var amt) ? amt : 0m);
        }
        ViewData["Agents"] = agents;
        var allUsers = await _auth.ListAsync(ct);
        // البطء: كانت الصفحة تعرض كل الحسابات (٢٧٦) بثلاثة نماذج لكل صف ⇒ ١.٣ م.ب و٧ ثوانٍ.
        // الآن: بحث + صفحة واحدة (٥٠ صفًا) — نفس الوظائف، بحجم وزمن أقل.
        const int pageSize = 50;
        var filtered = string.IsNullOrWhiteSpace(q)
            ? allUsers
            : allUsers.Where(u => (u.UserName ?? "").Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)
                               || (u.FullName ?? "").Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)
                               || (u.Email ?? "").Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        var pages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)pageSize));
        if (page < 1) page = 1;
        if (page > pages) page = pages;
        var users = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        ViewData["Q"] = q;
        ViewData["Page"] = page;
        ViewData["Pages"] = pages;
        ViewData["Total"] = filtered.Count;
        // تمييز الحسابات المُلزَمة بتغيير كلمتها: من علم الحساب نفسه، بلا أي كلمة مرور في الكود.
        var onDefault = users.Where(u => u.MustChangePassword).Select(u => u.Id).ToList();
        var employees = await _db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        var supervisors = await _db.Supervisors.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.FullName).ToListAsync(ct);
        return View(new UsersViewModel
        {
            Users = users,
            Offices = await _offices.ListAsync(false, ct),
            DefaultPasswordUserIds = onDefault,
            Employees = employees,
            Supervisors = supervisors
        });
    }

    // ===== شاشة مستقلة لحسابات الموظفين (أمر المالك ٢٨ ديسمبر) =====

    /// <summary>سطر شاشة حسابات الموظفين.</summary>
    public sealed record StaffRow(int Id, string UserName, string FullName, Role Role, string OfficeName, string OfficeCode, bool IsActive)
    {
        /// <summary>الحساب القديم للمكتب: محمي من الحذف.</summary>
        public bool IsLegacy => CodeBus.Core.Services.StaffAccounts.IsLegacy(UserName, OfficeCode);

        /// <summary>مكتب الحساب — تُستخدم لصفحة المكتب الواحد (أمر المالك ٢٩ ديسمبر).</summary>
        public int OfficeId { get; init; }
    }

    /// <summary>
    /// حسابات الموظفين في شاشة منفردة: مرتّبة أبجديًّا باسم الدخول، بالمكتب والدور والحالة،
    /// مع بحث وعدد لكل مكتب، وأزرار «＋ حساب» و«تعديل» و«حذف».
    /// الحذف إبطال (تعطيل) لا محو، ولا يمسّ الحساب القديم لكل مكتب. ولا تعيين كلمات مرور من هنا.
    /// </summary>
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> Staff(string? q, int? officeId, CancellationToken ct = default)
    {
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        var byId = offices.ToDictionary(o => o.Id, o => o);
        var users = await _db.Users.AsNoTracking().Where(u => u.OfficeId != null).ToListAsync(ct);
        var rows = users.Select(u =>
        {
            var off = u.OfficeId is int oid0 && byId.TryGetValue(oid0, out var o) ? o : null;
            return new StaffRow(u.Id, u.UserName, u.FullName, u.Role,
                off?.Name ?? "—", off?.Code ?? string.Empty, u.IsActive) { OfficeId = u.OfficeId ?? 0 };
        }).ToList();
        var term = (q ?? string.Empty).Trim();
        var filtered = term.Length == 0 ? rows : rows.Where(r =>
            r.UserName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || r.FullName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || r.OfficeName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();

        Office? office = null;
        if (officeId is int oid)
        {
            if (!byId.TryGetValue(oid, out office))
            {
                TempData["Error"] = "المكتب غير موجود.";
                return RedirectToAction(nameof(Staff));
            }
            filtered = filtered.Where(r => r.OfficeId == office.Id).ToList();
        }

        ViewData["Q"] = term;
        ViewData["Offices"] = offices.Select(o => (o.Id, o.Name, o.Code)).ToList();
        ViewData["OfficeCounts"] = office is null
            ? rows.GroupBy(r => r.OfficeName).Select(g => (Office: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList()
            : new List<(string Office, int Count)>();
        ViewData["Total"] = office is null ? rows.Count : rows.Count(r => r.OfficeId == office.Id);
        ViewData["Shown"] = filtered.Count;
        ViewData["OfficeId"] = office?.Id;
        ViewData["OfficeName"] = office?.Name;
        ViewData["OfficeCode"] = office?.Code;
        ViewData["OfficeGroup"] = office?.Group ?? "";
        ViewData["CanManage"] = User.ToRole() is Role.Owner or Role.Manager;
        return View(CodeBus.Core.Services.StaffAccounts.Sort(filtered, r => r.UserName, r => r.FullName));
    }

    /// <summary>«＋ حساب»: اسم دخول تلقائي «رمز المكتب-رقم»، وكلمة مرور عشوائية غير معروفة لأحد — المالك وحده يعيّنها.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> StaffCreate(int officeId, string? fullName, Role role, CancellationToken ct)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == officeId, ct);
        if (office is null) { TempData["Error"] = "المكتب غير موجود."; return RedirectToAction(nameof(Staff)); }
        var taken = new HashSet<string>(await _db.Users.Select(u => u.UserName).ToListAsync(ct), StringComparer.OrdinalIgnoreCase);
        var n = 1; while (taken.Contains(office.Code + "-" + n)) n++;
        var user = new AppUser
        {
            UserName = office.Code + "-" + n,
            FullName = string.IsNullOrWhiteSpace(fullName) ? office.Name + " " + n : fullName.Trim(),
            Role = role, OfficeId = office.Id, IsActive = true,
            PasswordHash = CodeBus.Core.Security.PasswordHasher.Hash(Guid.NewGuid().ToString("N") + "Aa1!"),
            CreatedAtUtc = DateTime.UtcNow, CreatedByUserId = User.ToActor(Machine.Describe(HttpContext)).UserId
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        new AuditService(_db, new CodeBus.Core.Services.SystemClock()).Log(User.ToActor(Machine.Describe(HttpContext)), "إنشاء حساب موظف", "User", user.UserName,
            $"{user.FullName} · {office.Name} · {user.Role} · بلا كلمة مرور معروفة (يعيّنها المالك)");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "أُنشئ الحساب " + user.UserName + " — كلمة المرور يعيّنها المالك من شاشة الحسابات.";
        return RedirectToAction(nameof(Staff));
    }

    /// <summary>«تعديل»: الاسم والدور والمكتب. لا كلمة مرور هنا.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> StaffUpdate(int userId, string fullName, Role role, int? officeId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) { TempData["Error"] = "الحساب غير موجود."; return RedirectToAction(nameof(Staff)); }
        user.FullName = (fullName ?? string.Empty).Trim();
        user.Role = role;
        if (officeId is int oid) user.OfficeId = oid;
        new AuditService(_db, new CodeBus.Core.Services.SystemClock()).Log(User.ToActor(Machine.Describe(HttpContext)), "تعديل حساب موظف", "User", user.UserName,
            $"{user.FullName} · {user.Role}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "حُفظ تعديل الحساب " + user.UserName + ".";
        return RedirectToAction(nameof(Staff));
    }

    /// <summary>«حذف»: إبطال (تعطيل) لا محو — ولا يمسّ الحساب القديم لكل مكتب.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> StaffVoid(int userId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) { TempData["Error"] = "الحساب غير موجود."; return RedirectToAction(nameof(Staff)); }
        var office = user.OfficeId is int oid2 ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid2, ct) : null;
        if (CodeBus.Core.Services.StaffAccounts.IsLegacy(user.UserName, office?.Code))
        {
            TempData["Error"] = "الحساب " + user.UserName + " هو الحساب القديم للمكتب — لا يُحذف ولا يُعطَّل من هنا.";
            return RedirectToAction(nameof(Staff));
        }
        user.IsActive = false;
        new AuditService(_db, new CodeBus.Core.Services.SystemClock()).Log(User.ToActor(Machine.Describe(HttpContext)), "إبطال حساب موظف (تعطيل لا محو)", "User", user.UserName,
            "عُطّل الحساب وبقي في القاعدة");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "عُطّل الحساب " + user.UserName + " وبقي في القاعدة (إبطال لا محو).";
        return RedirectToAction(nameof(Staff));
    }

    /// <summary>نوع الموظف والعمولة — القديمة: agentForm/agentSave.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAgentType(int userId, string kind, string? amount, CancellationToken ct)
    {
        var user = (await _auth.ListAsync(ct)).FirstOrDefault(u => u.Id == userId);
        if (user is null) { TempData["Error"] = "المستخدم غير موجود."; return RedirectToAction(nameof(Index)); }
        var email = (user.Email ?? user.UserName ?? string.Empty).ToLowerInvariant();
        decimal amt = 0m;
        decimal.TryParse(amount, out amt);
        if (kind == "agent" && !(amt > 0)) { TempData["Error"] = "أدخل مبلغ العمولة بالجنيه"; return RedirectToAction(nameof(Index)); }
        await _settings.SetAsync(SettingsService.AgentKey(email), kind == "agent" ? $"agent|{amt}" : "emp", ct);
        TempData["Success"] = kind == "agent" ? $"سُجّل وكيلًا بعمولة {amt:0.##} ج لكل تذكرة" : "سُجّل موظفًا";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        return View(new CreateUserRequest());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateUserRequest model, CancellationToken ct)
    {
        var result = await _auth.CreateUserAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error);
            ViewData["Offices"] = await _offices.ListAsync(true, ct);
            return View(model);
        }

        TempData["Success"] = $"تم إنشاء المستخدم {result.Value!.FullName} بدور {result.Value.Role.Ar()}.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetPassword(int userId, string newPassword, CancellationToken ct)
    {
        var result = await _auth.SetPasswordAsync(User.ToActor(Machine.Describe(HttpContext)), userId, newPassword, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else TempData["Success"] = "تم تحديث كلمة المرور.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// أمر المالك ٣٠ ديسمبر — «رسالة للمديرين»: شاشة تعرض المديرين بأسمائهم، ولكل اسم زر يفتح واتساب
    /// برسالة جاهزة (رصيد بتروآب). لا إرسال تلقائي: الواتساب يُفتح والنص جاهز، والإرسال بيده.
    /// نص الرسالة محفوظ في إعدادات البرنامج ويُحرَّر من هنا بيد المالك.
    /// </summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpGet]
    public async Task<IActionResult> Managers(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var managers = await _db.Users.AsNoTracking()
            .Where(u => u.Role == Role.Manager && u.IsActive)
            .OrderBy(u => u.FullName).ToListAsync(ct);
        ViewData["ManagersMessage"] = await _settings.GetAsync(
            SettingsService.ManagersMessage, SettingsService.DefaultManagersMessage, ct);
        ViewBag.CanEdit = Permissions.Has(actor.Role, Capability.ManageUsers);
        return View(managers);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> SaveManagersMessage(string? text, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        await _settings.SetAsync(SettingsService.ManagersMessage,
            string.IsNullOrWhiteSpace(text) ? SettingsService.DefaultManagersMessage : text!.Trim(), ct);
        _audit.Log(actor, "تعديل نص رسالة المديرين", "Settings", SettingsService.ManagersMessage,
            string.IsNullOrWhiteSpace(text) ? "النص الافتراضي" : "نص مخصص");
        TempData["Success"] = "حُفظ نص رسالة المديرين.";
        return RedirectToAction(nameof(Managers));
    }

    /// <summary>حفظ رقم الهاتف وحده — لا يمسّ الدور ولا المكتب ولا كلمة المرور.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePhone(int userId, string? phone, CancellationToken ct)
    {
        var result = await _auth.UpdateUserPhoneAsync(User.ToActor(Machine.Describe(HttpContext)), userId, phone, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "حُفظ رقم الهاتف."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Update(int userId, string fullName, string? phone, Role role, int? officeId, CancellationToken ct)
    {
        var result = await _auth.UpdateUserAsync(User.ToActor(Machine.Describe(HttpContext)), userId, fullName, phone, role, officeId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تعديل بيانات المستخدم." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(int userId, bool active, CancellationToken ct)
    {
        var result = await _auth.SetActiveAsync(User.ToActor(Machine.Describe(HttpContext)), userId, active, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else TempData["Success"] = active ? "تم تنشيط الحساب." : "تم تعطيل الحساب.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>الحماية (١): فتح قفل الحساب بعد خمس محاولات فاشلة.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unlock(int userId, CancellationToken ct)
    {
        var result = await _auth.UnlockAsync(User.ToActor(Machine.Describe(HttpContext)), userId, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        else
        {
            // بند ٨: فتح قفل حساب حدث حسّاس يُنبَّه به المالك.
            try
            {
                int? eventOfficeId = null;
                try
                {
                    var db = HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
                    eventOfficeId = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.OfficeId).FirstOrDefaultAsync(ct);
                }
                catch { }
                await HttpContext.RequestServices.GetRequiredService<CodeBus.Core.Services.NotificationService>()
                    .RaiseAsync("unlock", $"فتح قفل حساب رقم {userId}", $"فتح القفل بواسطة {User.Identity?.Name}", eventOfficeId, ct);
            }
            catch { }
            TempData["Success"] = "تم فتح قفل الحساب.";
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// شجرة حسابات الدخول (طلب المالك ٢٥ ديسمبر): المجموعة ← المكتب ← حساباته، مع عدد الحسابات أمام كل مكتب.
    /// قراءة فقط: لا تنشئ ولا تحذف. المكتب الرئيسي (بلا مجموعة) فرع مستقل أعلى الشجرة.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Tree(CancellationToken ct)
    {
        var offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        var users = await _db.Users.AsNoTracking().Where(u => u.OfficeId != null).ToListAsync(ct);

        var main = offices.Where(o => string.IsNullOrWhiteSpace(o.Group)).ToList();
        var said = offices.Where(o => string.Equals(o.Group, "said", StringComparison.OrdinalIgnoreCase)).ToList();
        var cairo = offices.Where(o => string.Equals(o.Group, "cairo", StringComparison.OrdinalIgnoreCase)).ToList();

        var model = new UsersTreeModel
        {
            Groups = new List<UsersTreeGroup>
            {
                new() { Key = "main", Title = "المكتب الرئيسي (مراقب عام — لا يتبع مجموعة)", Offices = Build(main, users) },
                new() { Key = "said", Title = "مكاتب الصعيد", Offices = Build(said, users) },
                new() { Key = "cairo", Title = "مكاتب القاهرة", Offices = Build(cairo, users) }
            },
            TotalOffices = offices.Count,
            TotalOfficeUsers = users.Count,
            TargetPerOffice = 10
        };
        return View(model);
    }

    /// <summary>إنشاء عشرة حسابات لمكاتب معتمدة (المالك فقط). لا يحذف ولا يعطّل، ويكمل الناقص.</summary>
    [HttpPost]
    public async Task<IActionResult> ProvisionAccounts([FromBody] List<int> officeIds, [FromServices] OfficeAccountsService svc, CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var result = await svc.ProvisionAsync(officeIds ?? new List<int>(), User.ToActor(Machine.Describe(HttpContext)), ct);
        return Json(new { ok = result.Succeeded, created = result.Value?.Created ?? 0, skipped = result.Value?.Skipped ?? 0, error = result.Error });
    }

    /// <summary>
    /// تجهيز شجرة الحسابات (قرار المالك ٢٥ ديسمبر): إعادة تسمية المكتب الرئيسي، إنشاء «مكتب القاهرة الرئيسي»
    /// بخزينته وحسابه، ثم إنشاء الحسابات (١٠ لكل مكتب عامل، ٥ لكل مكتب رئيسي). لا يحذف ولا يعطّل شيئًا.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> SetupTree([FromServices] OfficeService offices, [FromServices] OfficeAccountsService accounts, CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var actor = User.ToActor(Machine.Describe(HttpContext));

        var renamed = false;
        var main = await _db.Offices.FirstOrDefaultAsync(o => o.Code == "OF1", ct);
        if (main is not null && main.Name != "مكتب الصعيد الرئيسي")
        {
            var r = await offices.UpdateAsync(actor, main.Id, "مكتب الصعيد الرئيسي", main.Phone, main.Address, ct, main.Group);
            renamed = r.Succeeded;
        }

        var cairoMain = await _db.Offices.FirstOrDefaultAsync(o => o.Name == "مكتب القاهرة الرئيسي", ct);
        var createdOffice = false;
        if (cairoMain is null)
        {
            var r = await offices.CreateAsync(actor, new CreateOfficeRequest { Code = "OF2", Name = "مكتب القاهرة الرئيسي" }, ct);
            if (!r.Succeeded) return Json(new { ok = false, step = "office", error = r.Error });
            cairoMain = r.Value;
            createdOffice = true;
        }

        // المكتبان الرئيسيان ٥ لكل واحد، والباقي ١٠.
        var all = await _db.Offices.Where(o => o.IsActive).ToListAsync(ct);
        var mainIds = new HashSet<int>(all.Where(o => string.IsNullOrWhiteSpace(o.Group)).Select(o => o.Id));
        var counts = all.ToDictionary(o => o.Id, o => mainIds.Contains(o.Id) ? 5 : 10);
        var provisioned = await accounts.ProvisionAsync(counts, actor, ct);

        return Json(new
        {
            ok = provisioned.Succeeded,
            renamed,
            createdOffice,
            cairoMainId = cairoMain?.Id,
            offices = counts.Count,
            created = provisioned.Value?.Created ?? 0,
            skipped = provisioned.Value?.Skipped ?? 0,
            error = provisioned.Error
        });
    }

    /// <summary>
    /// تنظيف حسابات أُنشئت بالخطأ على مكاتب غير معتمدة (قرار المالك ٢٥ ديسمبر).
    /// يقبل قائمة المكاتب المعتمدة صراحةً، ويحذف أو يعطّل حسابات المكاتب الأخرى التي أنشأها التجهيز فقط
    /// (أسماء الدخول بنمط «رمز-رقم») ولا يمسّ أي حساب قديم.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CleanupUnapprovedAccounts([FromQuery] string mode, [FromBody] List<int> approvedOfficeIds,
        [FromServices] CodeBus.Core.Services.OfficeAccountsService accounts, CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        if (mode != "delete" && mode != "deactivate")
            return Json(new { ok = false, error = "mode يجب أن يكون delete أو deactivate" });

        var approved = new HashSet<int>(approvedOfficeIds ?? new List<int>());
        var offices = await _db.Offices.ToListAsync(ct);
        var targets = new List<AppUser>();
        foreach (var o in offices.Where(o => !approved.Contains(o.Id)))
        {
            var prefix = o.Code + "-";
            var rows = await _db.Users.Where(u => u.OfficeId == o.Id && u.UserName.StartsWith(prefix)).ToListAsync(ct);
            targets.AddRange(rows);
        }

        var names = targets.Select(u => u.UserName).ToList();
        if (mode == "delete") _db.Users.RemoveRange(targets);
        else foreach (var u in targets) u.IsActive = false;
        await _db.SaveChangesAsync(ct);

        _audit.Log(User.ToActor(Machine.Describe(HttpContext)), mode == "delete" ? "حذف حسابات غير معتمدة" : "تعطيل حسابات غير معتمدة",
            "Users", targets.Count.ToString(), $"مكاتب غير معتمدة · {targets.Count} حسابًا");
        await _db.SaveChangesAsync(ct);

        return Json(new { ok = true, mode, affected = targets.Count, offices = offices.Count(o => !approved.Contains(o.Id)), sample = names.Take(5) });
    }

    /// <summary>
    /// إعادة تسمية أسماء الدخول للحسابات المنشأة إلى الأسماء اللاتينية المعتمدة (قرار المالك ٢٥ ديسمبر):
    /// تعديل اسم الدخول نفسه، بلا حذف ولا إنشاء جديد. يتخطى أي اسم مشغول ويُبلغ به.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> RenameOfficeAccounts([FromServices] CodeBus.Core.Services.OfficeAccountsService accounts, CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var result = await accounts.RenameToLatinAsync(User.ToActor(Machine.Describe(HttpContext)), ct);
        return Json(new { ok = result.Succeeded, renamed = result.Value?.Renamed ?? 0, skipped = result.Value?.Skipped ?? 0, conflicts = result.Value?.Conflicts, error = result.Error });
    }

    private static readonly int[] ApprovedWorking = { 44, 45, 38, 37, 39, 40, 42, 41, 33, 50, 47, 31, 30, 35 };

    /// <summary>جدول أعداد الحسابات لكل مكتب مقابل المستهدف.</summary>
    [HttpGet]
    public async Task<IActionResult> AccountsAudit([FromServices] OfficeAccountsService accounts, CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var mains = await _db.Offices.Where(o => string.IsNullOrWhiteSpace(o.Group)).Select(o => o.Id).ToListAsync(ct);
        var rows = await accounts.AuditAsync(ApprovedWorking.ToHashSet(), mains.ToHashSet(), ct);
        return Json(new { ok = true, total = rows.Sum(r => r.Actual), rows });
    }

    /// <summary>يضبط كل مكتب على عدده المستهدف (يحذف الزائد من حسابات التجهيز فقط وينشئ الناقص).</summary>
    [HttpPost]
    public async Task<IActionResult> EnforceAccountTargets([FromServices] OfficeAccountsService accounts, CancellationToken ct)
    {
        if (User.ToRole() != Role.Owner) return Forbid();
        var mains = await _db.Offices.Where(o => string.IsNullOrWhiteSpace(o.Group)).Select(o => o.Id).ToListAsync(ct);
        var r = await accounts.EnforceTargetsAsync(ApprovedWorking.ToHashSet(), mains.ToHashSet(), User.ToActor(Machine.Describe(HttpContext)), ct);
        return Json(new { ok = r.Succeeded, deleted = r.Value.Item1, created = r.Value.Item2, error = r.Error });
    }

    private static List<UsersTreeOffice> Build(List<Office> offices, List<AppUser> users) =>
        offices.Select(o => new UsersTreeOffice
        {
            OfficeId = o.Id,
            Code = o.Code,
            Name = o.Name,
            IsActive = o.IsActive,
            Users = users.Where(u => u.OfficeId == o.Id)
                         .OrderBy(u => u.UserName)
                         .Select(u => new UsersTreeUser { UserId = u.Id, UserName = u.UserName, FullName = u.FullName, Role = u.Role, IsActive = u.IsActive })
                         .ToList()
        }).ToList();
}
