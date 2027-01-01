using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// شاشة «الكاميرات» (أمر المالك ٣٠ ديسمبر): أحد عشر مدخلًا بأسمائها، لكل واحد رابط يُحرَّر هنا.
/// الرابط فقط في هذه المرحلة — لا بث داخل البرنامج. الأسماء في القاعدة لا في الكود.
/// </summary>
[Authorize]
public class CamerasController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly SettingsService _settings;

    /// <summary>الأسماء الأولية كما حدّدها المالك، بهذا الترتيب — تُزرع مرة واحدة فقط حين يكون الجدول فارغًا.</summary>
    public static readonly string[] DefaultNames =
    {
        "كاميرا جراج الصعيد", "كاميرا جراج القاهرة", "كاميرا مكتب جهينة", "كاميرا مكتب طهطا",
        "كاميرا مكتب شطورة", "كاميرا مكتب طما", "كاميرا مكتب المرج", "كاميرا مكتب الترعة",
        "كاميرا مكتب رمسيس", "كاميرا مكتب الجيزة", "كاميرا مكتب جسر السويس"
    };

    public CamerasController(CodeBusDbContext db, IAppClock clock, AuditService audit, SettingsService settings)
    { _db = db; _clock = clock; _audit = audit; _settings = settings; }

    /// <summary>مفتاح وكيل المكتب: سرّ واحد يُولَّد مرة ويُعرض للمسؤولين في الشاشة لينسخه في برنامج المكتب.</summary>
    public const string PushTokenKey = "cameras.pushToken";

    /// <summary>
    /// سرّ رمز البث (قرار main ٣١ ديسمبر): لا يُفتح نفق البث إلا برمز مشتق من هذا السرّ وتاريخ اليوم،
    /// فيتبدّل تلقائيًا كل يوم بلا أي تواصل بين البرنامج والوكيل.
    /// </summary>
    public const string StreamSecretKey = "cameras.streamSecret";

    /// <summary>رمز اليوم: HMAC-SHA256 للسرّ على تاريخ القاهرة بصيغة yyyyMMdd، أول ٢٠ حرفًا base64url.</summary>
    public static string StreamTokenFor(string secret, DateTime cairoDate)
    {
        using var h = new System.Security.Cryptography.HMACSHA256(System.Text.Encoding.UTF8.GetBytes(secret));
        var mac = h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(cairoDate.ToString("yyyyMMdd")));
        return Convert.ToBase64String(mac).Replace("+", "-").Replace("/", "_").TrimEnd('=')[..20];
    }

    private async Task EnsureSeedAsync(CancellationToken ct)
    {
        try
        {
            if (await _db.Cameras.AnyAsync(ct)) return;
            for (var i = 0; i < DefaultNames.Length; i++)
                _db.Cameras.Add(new Camera { Name = DefaultNames[i], Sort = i + 1, IsActive = true, CreatedAtUtc = _clock.UtcNow });
            await _db.SaveChangesAsync(ct);
        }
        catch { /* الشاشة لا تسقط؛ تظهر فارغة ويُضاف المدخل يدويًا */ }
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await EnsureSeedAsync(ct);
        var rows = await _db.Cameras.AsNoTracking().OrderBy(c => c.Sort).ThenBy(c => c.Id).ToListAsync(ct);
        // مفتاح وكيل المكتب (أمر المالك ٣١ ديسمبر): يُولَّد مرة واحدة ويُعرض لصاحب صلاحية المكاتب.
        var token = await _settings.GetAsync(PushTokenKey, "", ct);
        if (string.IsNullOrWhiteSpace(token))
        {
            token = Guid.NewGuid().ToString("N");
            await _settings.SetAsync(PushTokenKey, token, ct);
        }
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["PushToken"] = Permissions.Has(actor.Role, Capability.ManageOffices) ? token : null;

        // رمز البث اليوم (يتبدّل كل يوم تلقائيًا): يُضاف إلى رابط كل مدخل عند التشغيل.
        var secret = await _settings.GetAsync(StreamSecretKey, "", ct);
        if (string.IsNullOrWhiteSpace(secret))
        {
            secret = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            await _settings.SetAsync(StreamSecretKey, secret, ct);
        }
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        ViewData["StreamToken"] = StreamTokenFor(secret, today);
        ViewData["StreamSecretForAgent"] = Permissions.Has(actor.Role, Capability.ManageOffices) ? secret : null;
        ViewData["PushHost"] = $"{Request.Scheme}://{Request.Host}";
        return View(rows);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageOffices)]
    public async Task<IActionResult> Save(int id, string? name, string? url, int? cameraCount, string? streamUrl, IFormFile? qr, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var cam = await _db.Cameras.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cam is null) { TempData["Error"] = "المدخل غير موجود."; return RedirectToAction(nameof(Index)); }
        var nm = (name ?? "").Trim();
        if (nm.Length < 2) { TempData["Error"] = "اسم الكاميرا مطلوب."; return RedirectToAction(nameof(Index)); }
        var u = (url ?? "").Trim();
        if (u.Length > 0 && !(u.StartsWith("http://") || u.StartsWith("https://") || u.StartsWith("rtsp://") || u.StartsWith("uniease://") || u.StartsWith("unvlink://")))
            u = "https://" + u;
        if (u.Length > 500) u = u[..500];
        cam.Name = nm;
        cam.Url = u.Length == 0 ? null : u;
        // عدد الكاميرات (طلب المالك ٣١ ديسمبر): اختياري — الفراغ يعني غير مسجَّل.
        cam.CameraCount = cameraCount is > 0 and <= 999 ? cameraCount : null;
        // رابط البث المباشر (طلب المالك ٣١ ديسمبر): يبقى فارغًا حتى يصل من وكيل المكتب.
        var su = (streamUrl ?? "").Trim();
        if (su.Length > 0 && !su.StartsWith("http://") && !su.StartsWith("https://")) su = "https://" + su;
        cam.StreamUrl = su.Length == 0 ? null : (su.Length > 500 ? su[..500] : su);
        // صورة الرمز (طلب المالك ٣١ ديسمبر): تُرفع مرة، والرمز الجديد يستبدل القديم بلا حذف يدوي.
        var qrName = await SaveQrAsync(qr, ct);
        if (qrName is not null)
        {
            DeleteQrFile(cam.QrImage);
            cam.QrImage = qrName;
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعديل كاميرا", "Camera", id.ToString(), nm
            + (cam.Url is null ? " — بلا رابط" : " — " + cam.Url)
            + (cam.CameraCount is int cc ? " — " + cc + " كاميرا" : "")
            + (qrName is null ? "" : " — رُفع رمز UniEase"));
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "حُفظت الكاميرا.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>عرض صورة رمز UniEase لمدخل — للمسجّلين فقط، وبحجمها الأصلي عند الضغط على «إظهار الرمز».</summary>
    [RequireCapability(Capability.ViewCameras)]
    public async Task<IActionResult> Qr(int id, CancellationToken ct)
    {
        var cam = await _db.Cameras.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cam?.QrImage is null) return NotFound();
        var name = System.IO.Path.GetFileName(cam.QrImage);
        if (string.IsNullOrWhiteSpace(name)) return NotFound();
        var full = System.IO.Path.Combine(QrDir, name);
        if (!System.IO.File.Exists(full)) return NotFound();
        var type = name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            ? "image/jpeg" : "image/png";
        Response.Headers["Cache-Control"] = "private, max-age=60";
        return PhysicalFile(full, type);
    }

    /// <summary>
    /// وكيل المكتب يرفع آخر صورة (أمر المالك ٣١ ديسمبر): بلا تسجيل دخول، بمفتاح في الترويسة X-Camera-Token،
    /// ولا يقبل إلا صورة JPEG/PNG. لا يُستخدم لأي كتابة أخرى.
    /// </summary>
    [HttpPost]
    [IgnoreAntiforgeryToken]
    [AllowAnonymous]
    public async Task<IActionResult> Push(int id, [FromHeader(Name = "X-Camera-Token")] string? token,
        [FromQuery(Name = "token")] string? queryToken, IFormFile? image, CancellationToken ct)
    {
        var expected = await _settings.GetAsync(PushTokenKey, "", ct);
        var given = string.IsNullOrWhiteSpace(token) ? queryToken : token;
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(given)
            || !string.Equals(expected, given.Trim(), StringComparison.Ordinal))
            return Unauthorized(new { ok = false, error = "bad_token" });
        var cam = await _db.Cameras.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cam is null) return NotFound(new { ok = false, error = "no_camera" });
        if (image is null || image.Length <= 0 || image.Length > 6 * 1024 * 1024)
            return BadRequest(new { ok = false, error = "no_image" });
        var ext = System.IO.Path.GetExtension(image.FileName).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png")) return BadRequest(new { ok = false, error = "bad_type" });
        System.IO.Directory.CreateDirectory(SnapDir);
        var name = "snap-" + id + "-" + Guid.NewGuid().ToString("N")[..12] + ext;
        try
        {
            await using (var fs = System.IO.File.Create(System.IO.Path.Combine(SnapDir, name)))
                await image.CopyToAsync(fs, ct);
        }
        catch { return StatusCode(500, new { ok = false, error = "save_failed" }); }
        var old = cam.LiveImage;
        cam.LiveImage = name;
        cam.LiveAtUtc = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        DeleteSnapFile(old);
        return Json(new { ok = true, camera = cam.Name, at = cam.LiveAtUtc });
    }

    /// <summary>آخر صورة وصلت من وكيل المكتب لهذا المدخل.</summary>
    [RequireCapability(Capability.ViewCameras)]
    public async Task<IActionResult> Snap(int id, CancellationToken ct)
    {
        var cam = await _db.Cameras.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cam?.LiveImage is null) return NotFound();
        var name = System.IO.Path.GetFileName(cam.LiveImage);
        if (string.IsNullOrWhiteSpace(name)) return NotFound();
        var full = System.IO.Path.Combine(SnapDir, name);
        if (!System.IO.File.Exists(full)) return NotFound();
        var type = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
        Response.Headers["Cache-Control"] = "private, no-store";
        return PhysicalFile(full, type);
    }

    private static string SnapDir => System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "camerasnap");

    private static void DeleteSnapFile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var full = System.IO.Path.Combine(SnapDir, System.IO.Path.GetFileName(name));
            if (System.IO.File.Exists(full)) System.IO.File.Delete(full);
        }
        catch { /* صورة قديمة لا تمنع الحفظ */ }
    }

    private static string QrDir => System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "cameraqr");

    /// <summary>حفظ صورة الرمز: png/jpg فقط وحتى ٤ ميجابايت. ترجع اسم الملف أو null.</summary>
    private static async Task<string?> SaveQrAsync(IFormFile? qr, CancellationToken ct)
    {
        if (qr is null || qr.Length <= 0 || qr.Length > 4 * 1024 * 1024) return null;
        var ext = System.IO.Path.GetExtension(qr.FileName).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg")) return null;
        System.IO.Directory.CreateDirectory(QrDir);
        var name = "qr-" + Guid.NewGuid().ToString("N") + ext;
        try
        {
            await using var fs = System.IO.File.Create(System.IO.Path.Combine(QrDir, name));
            await qr.CopyToAsync(fs, ct);
            return name;
        }
        catch { return null; }
    }

    private static void DeleteQrFile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var full = System.IO.Path.Combine(QrDir, System.IO.Path.GetFileName(name));
            if (System.IO.File.Exists(full)) System.IO.File.Delete(full);
        }
        catch { /* ملف قديم لا يمنع الحفظ */ }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageOffices)]
    public async Task<IActionResult> Add(string? name, string? url, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var nm = (name ?? "").Trim();
        if (nm.Length < 2) { TempData["Error"] = "اسم الكاميرا مطلوب."; return RedirectToAction(nameof(Index)); }
        var u = (url ?? "").Trim();
        if (u.Length > 0 && !(u.StartsWith("http://") || u.StartsWith("https://") || u.StartsWith("rtsp://") || u.StartsWith("uniease://") || u.StartsWith("unvlink://")))
            u = "https://" + u;
        var maxSort = await _db.Cameras.AsNoTracking().Select(c => (int?)c.Sort).MaxAsync(ct) ?? 0;
        var cam = new Camera { Name = nm, Url = u.Length == 0 ? null : (u.Length > 500 ? u[..500] : u), Sort = maxSort + 1, IsActive = true, CreatedAtUtc = _clock.UtcNow };
        _db.Cameras.Add(cam);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة كاميرا", "Camera", cam.Id.ToString(), nm);
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "أُضيف مدخل كاميرا جديد.";
        return RedirectToAction(nameof(Index));
    }
}
