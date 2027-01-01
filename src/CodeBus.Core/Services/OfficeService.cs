using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>المكاتب والفروع. المالك ينشئها، والكل يقرأ ما يحتاجه منها.</summary>
public class OfficeService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public OfficeService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public async Task<IReadOnlyList<Office>> ListAsync(bool onlyActive = false, CancellationToken ct = default)
    {
        // كاش قصير (٢٠ ثانية) يُبطَل عند أي تعديل مكتب: يوفّر استعلامًا في كل صفحة.
        var scope = Data.StaticCache.Scope(_db.Database.GetConnectionString());
        if (Data.StaticCache.TryOffices(scope, onlyActive, out var cached)) return cached;
        // ترتيب واحد للمكاتب في كل الشاشات (أمر المالك ٣١ ديسمبر): مجموعة ثم محطة، والرئيسي أولًا.
        var all = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        Data.StaticCache.PutOffices(scope, all);
        return onlyActive ? all.Where(o => o.IsActive).ToList() : all;
    }

    public async Task<Office?> FindAsync(int id, CancellationToken ct = default)
        => await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);

    public async Task<OperationResult<Office>> CreateAsync(Actor actor, CreateOfficeRequest request, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult<Office>.Fail("إنشاء المكاتب من صلاحية المالك فقط.", "forbidden");

        var code = (request.Code ?? string.Empty).Trim().ToUpperInvariant();
        var name = (request.Name ?? string.Empty).Trim();

        if (code.Length < 2) return OperationResult<Office>.Fail("رمز المكتب مطلوب (حرفان على الأقل).", "invalid_code");
        if (name.Length < 3) return OperationResult<Office>.Fail("اسم المكتب مطلوب.", "invalid_name");
        if (await _db.Offices.AnyAsync(o => o.Code == code, ct))
            return OperationResult<Office>.Fail("رمز المكتب مستخدم بالفعل.", "duplicate_code");

        var office = new Office
        {
            Code = code,
            Name = name,
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone!.Trim(),
            Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address!.Trim(),
            IsActive = true,
            CreatedAtUtc = _clock.UtcNow
        };
        _db.Offices.Add(office);
        await _db.SaveChangesAsync(ct);

        // قرار المالك ٢٥ ديسمبر: إنشاء المكتب يُنشئ خزينته وحسابه في دليل الحسابات تلقائيًا (بلا قيد افتتاحي).
        var accountCode = $"1010-{office.Id}";
        if (!await _db.Accounts.AnyAsync(a => a.Code == accountCode, ct))
        {
            _db.Accounts.Add(new Account
            {
                Code = accountCode, Name = $"خزينة {office.Name}", Type = "asset", Nature = "dr",
                IsActive = true, CreatedAtUtc = _clock.UtcNow
            });
        }
        if (!await _db.CashBoxes.AnyAsync(b => b.OfficeId == office.Id, ct))
        {
            _db.CashBoxes.Add(new CashBox
            {
                OfficeId = office.Id, Name = $"خزنة {office.Name}", OpeningBalance = 0m,
                AccountCode = accountCode, IsActive = true, CreatedAtUtc = _clock.UtcNow
            });
        }

        Data.StaticCache.InvalidateOffices(Data.StaticCache.Scope(_db.Database.GetConnectionString()));
        _audit.Log(actor, "إنشاء مكتب", "Office", office.Id.ToString(),
            $"مكتب {office.Name} ({office.Code}) · خزنة وحساب {accountCode}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Office>.Ok(office);
    }

    /// <summary>
    /// حذف مكتب (أمر المالك ٣١ ديسمبر: «اعطني إتاحة اني احذف مكتب»).
    /// المالك وحده. لا يُحذف مكتب له أثر: مستخدمون أو تذاكر أو رحلات أو خزنة أو حركة خزينة أو قيود —
    /// ويُشرح السبب بالعربية. المكتب الفارغ يُحذف مع حساب خزينته الفارغ، ويُسجَّل الحذف في سجل التدقيق.
    /// </summary>
    public async Task<OperationResult> DeleteAsync(Actor actor, int id, CancellationToken ct = default, bool deleteUsers = false)
    {
        if (actor.Role != Role.Owner)
            return OperationResult.Fail("حذف المكتب من صلاحية المالك وحده.", "forbidden");

        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return OperationResult.Fail("المكتب غير موجود.", "not_found");
        // أمر المالك ٣١ ديسمبر: أُذن بحذف المكتب الرئيسي نفسه. الحماية الباقية: لا يُحذف آخر مكتب في البرنامج.
        var activeOffices = await _db.Offices.CountAsync(o => o.IsActive, ct);
        if (office.IsActive && activeOffices <= 1)
            return OperationResult.Fail("لا يمكن حذف آخر مكتب نشط في البرنامج — لا يبقى أحد يعمل.", "last_office");

        var users = await _db.Users.CountAsync(u => u.OfficeId == id, ct);
        var tickets = await _db.Tickets.CountAsync(t => t.OfficeId == id, ct);
        var trips = await _db.Trips.CountAsync(t => t.OfficeId == id, ct);
        var boxes = await _db.CashBoxes.CountAsync(b => b.OfficeId == id, ct);
        var boxIds = await _db.CashBoxes.Where(b => b.OfficeId == id).Select(b => b.Id).ToListAsync(ct);
        var boxMoves = await _db.TreasuryTransactions.CountAsync(t => t.OfficeId == id || (t.CashBoxId != null && boxIds.Contains(t.CashBoxId!.Value)), ct);

        // أمر المالك ٣١ ديسمبر (بعد سؤاله صريحًا): يُحذف المكتب مع حساباته، إلا حسابًا بدور المالك — لا يُحذف أبدًا.
        var ownerAccounts = deleteUsers
            ? await _db.Users.CountAsync(u => u.OfficeId == id && u.Role == Role.Owner, ct)
            : 0;
        if (ownerAccounts > 0)
            return OperationResult.Fail($"لا يمكن حذف «{office.Name}»: فيه {ownerAccounts} حساب بدور المالك. حذفه يقفل النظام على صاحبه.", "has_owner");

        var blockers = new List<string>();
        if (users > 0 && !deleteUsers) blockers.Add($"{users} مستخدم");
        if (tickets > 0) blockers.Add($"{tickets} تذكرة");
        if (trips > 0) blockers.Add($"{trips} رحلة");
        if (boxMoves > 0) blockers.Add($"{boxMoves} حركة خزينة");
        if (blockers.Count > 0)
            return OperationResult.Fail(
                $"لا يمكن حذف «{office.Name}»: عليه {string.Join(" · ", blockers)}. لن يُحذف شيء. انقل الأثر أولًا أو أغلق المكتب بدل حذفه.",
                "has_history");

        // المكتب فارغ: يُحذف مع خزائنه وحساب خزينته إن لم يكن عليه قيود.
        var accountCode = $"1010-{office.Id}";
        var hasJournal = await _db.JournalLines.AnyAsync(l => l.AccountCode == accountCode, ct);
        if (hasJournal)
            return OperationResult.Fail($"لا يمكن حذف «{office.Name}»: حساب خزينته {accountCode} عليه قيود في اليومية. أغلق المكتب بدل حذفه.", "has_journal");

        var userList = deleteUsers
            ? await _db.Users.Where(u => u.OfficeId == id).ToListAsync(ct)
            : new List<AppUser>();
        if (userList.Count > 0) _db.Users.RemoveRange(userList);

        var boxList = await _db.CashBoxes.Where(b => b.OfficeId == id).ToListAsync(ct);
        if (boxList.Count > 0) _db.CashBoxes.RemoveRange(boxList);
        var account = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == accountCode, ct);
        if (account is not null) _db.Accounts.Remove(account);
        _db.Offices.Remove(office);

        // أمر المالك ٣١ ديسمبر (الخيار أ): رفع الحارس لهذين المكتبين وحساباتهما فقط، ثم إعادته فورًا بعد الحفظ.
        _db.AllowHardDeleteOfficeIds.Add(id);
        try
        {
        _audit.Log(actor, "حذف مكتب", "Office", id.ToString(),
            $"حُذف المكتب «{office.Name}» ({office.Code}) — حذفه {actor.UserName} — حسابات محذوفة: {userList.Count}"
            + (userList.Count > 0 ? $" ({string.Join("، ", userList.Select(u => u.UserName))})" : string.Empty)
            + $" — خزائن محذوفة: {boxList.Count}");
        await _db.SaveChangesAsync(ct);
        }
        finally
        {
            _db.AllowHardDeleteOfficeIds.Remove(id);
        }
        Data.StaticCache.InvalidateOffices(Data.StaticCache.Scope(_db.Database.GetConnectionString()));
        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateAsync(Actor actor, int id, string name, string? phone, string? address, CancellationToken ct = default, string? group = null,
        string? latitude = null, string? longitude = null, string? mapUrl = null,
        string? walletNumber = null, string? instaPayAddress = null, bool regeneratePayToken = false)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("تعديل المكاتب من صلاحية المالك فقط.", "forbidden");

        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return OperationResult.Fail("المكتب غير موجود.", "not_found");
        if (group is not null)
            office.Group = group is "said" or "cairo" ? group : null;

        var newName = (name ?? string.Empty).Trim();
        if (newName.Length < 3) return OperationResult.Fail("اسم المكتب مطلوب.", "invalid_name");

        office.Name = newName;
        office.Phone = string.IsNullOrWhiteSpace(phone) ? null : phone!.Trim();
        office.Address = string.IsNullOrWhiteSpace(address) ? null : address!.Trim();
        // أمر المالك ٢٥ ديسمبر: إحداثيات المكتب ورابط خريطته — تظهر للراكب في صفحة التقييم.
        office.Latitude = decimal.TryParse((latitude ?? "").Trim(), System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var la) ? la : null;
        office.Longitude = decimal.TryParse((longitude ?? "").Trim(), System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var lo) ? lo : null;
        office.MapUrl = string.IsNullOrWhiteSpace(mapUrl) ? null : mapUrl!.Trim();
        // طلب المالك ٢٦ ديسمبر: بيانات الدفع الإلكتروني لهذا المكتب وحده + رمز عشوائي غير قابل للتخمين.
        office.WalletNumber = string.IsNullOrWhiteSpace(walletNumber) ? null : walletNumber!.Trim();
        office.InstaPayAddress = string.IsNullOrWhiteSpace(instaPayAddress) ? null : instaPayAddress!.Trim();
        if (regeneratePayToken || string.IsNullOrWhiteSpace(office.PayToken))
            office.PayToken = NewPayToken();
        _audit.Log(actor, "تعديل مكتب", "Office", office.Id.ToString(), "تعديل بيانات " + office.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>رمز عشوائي غير قابل للتخمين لرابط دفع المكتب (٩ بايت = ١٨ حرفًا ست عشريًا).</summary>
    public static string NewPayToken() =>
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9)).ToLowerInvariant();

    /// <summary>بيانات الدفع الإلكتروني للمكتب وحدها (طلب المالك ٢٦ ديسمبر) — بلا مساس ببقية بيانات المكتب.</summary>
    public async Task<OperationResult> UpdatePayAsync(Actor actor, int id, string? walletNumber, string? instaPayAddress,
        string? instaPayLink, bool regeneratePayToken, CancellationToken ct = default, string? vodafoneQrUrl = null)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("تعديل المكاتب من صلاحية المالك فقط.", "forbidden");
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return OperationResult.Fail("المكتب غير موجود.", "not_found");
        office.WalletNumber = string.IsNullOrWhiteSpace(walletNumber) ? null : walletNumber!.Trim();
        office.InstaPayAddress = string.IsNullOrWhiteSpace(instaPayAddress) ? null : instaPayAddress!.Trim();
        var ilink = string.IsNullOrWhiteSpace(instaPayLink) ? null : instaPayLink!.Trim();
        if (ilink is not null && !ilink.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ilink = "https://" + ilink;
        office.InstaPayLink = ilink;
        // أمر المالك ٢:٣٢ ص: صورة QR فودافون كاش للتاجر — تُعرض في صفحة الدفع ليمسحها العميل من جهاز آخر.
        var qr = string.IsNullOrWhiteSpace(vodafoneQrUrl) ? null : vodafoneQrUrl!.Trim();
        if (qr is not null && !qr.StartsWith("http", StringComparison.OrdinalIgnoreCase)) qr = "https://" + qr;
        office.VodafoneQrUrl = qr;
        if (regeneratePayToken || string.IsNullOrWhiteSpace(office.PayToken)) office.PayToken = NewPayToken();
        _audit.Log(actor, "بيانات دفع مكتب", "Office", office.Id.ToString(), "تحديث بيانات الدفع لـ " + office.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> SetActiveAsync(Actor actor, int id, bool active, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("إدارة المكاتب من صلاحية المالك فقط.", "forbidden");

        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return OperationResult.Fail("المكتب غير موجود.", "not_found");
        if (!active && await _db.Users.AnyAsync(u => u.OfficeId == id && u.IsActive, ct))
            return OperationResult.Fail("لا يمكن إغلاق مكتب به مستخدمون نشطون. انقل المستخدمين أو عطّلهم أولًا.", "office_has_users");

        office.IsActive = active;
        _audit.Log(actor, active ? "تنشيط مكتب" : "إغلاق مكتب", "Office", office.Id.ToString(), office.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// عنوان كاميرات المكتب (أمر المالك ٣٠ ديسمبر): يُحفظ من شاشة المكتب، ويُترك فارغًا الآن.
    /// لا يفتح شيئًا بنفسه ولا يخمّن عنوانًا.
    /// </summary>
    public async Task<(bool Ok, string Message)> SaveCamerasAsync(Actor actor, int id, string? camerasUrl, CancellationToken ct = default)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return (false, "المكتب غير موجود.");
        var url = (camerasUrl ?? "").Trim();
        if (url.Length > 0 && !(url.StartsWith("http://") || url.StartsWith("https://") || url.StartsWith("uniease://") || url.StartsWith("unvlink://")))
            url = "https://" + url;
        if (url.Length > 500) url = url[..500];
        office.CamerasUrl = url.Length == 0 ? null : url;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعديل عنوان كاميرات المكتب", "Office", id.ToString(),
            office.Name + (office.CamerasUrl is null ? " — أُفرغ" : " — " + office.CamerasUrl));
        await _db.SaveChangesAsync(ct);
        return (true, office.CamerasUrl is null ? "أُفرغ عنوان الكاميرات لهذا المكتب." : "حُفظ عنوان كاميرات المكتب.");
    }
}
