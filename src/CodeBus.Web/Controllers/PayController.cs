using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// صفحة دفع عامة لكل مكتب على حدة (طلب المالك ٢٦ ديسمبر): رابط عشوائي غير قابل للتخمين،
/// تُفتح بمسح رمز QR من كاشير المكتب بلا تسجيل، وتعرض بيانات دفع هذا المكتب فقط.
/// </summary>
public class PayController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly CodeBus.Core.Services.SettingsService _settings;

    public PayController(CodeBusDbContext db, IWebHostEnvironment env, IAppClock clock, AuditService audit,
        CodeBus.Core.Services.SettingsService settings)
    {
        _db = db; _env = env; _clock = clock; _audit = audit; _settings = settings;
    }

    /// <summary>شعار كود باص مضمّنًا base64 — الصفحات العامة لا تصل إلى الملفات الساكنة (تحتاج دخولًا).</summary>
    private string LogoDataUri()
    {
        var path = Path.Combine(_env.WebRootPath ?? "wwwroot", "img", "kodbus-logo.png");
        if (!System.IO.File.Exists(path))
            path = Path.Combine(AppContext.BaseDirectory, "wwwroot", "img", "kodbus-logo.png");
        if (!System.IO.File.Exists(path)) return "";
        return "data:image/png;base64," + Convert.ToBase64String(System.IO.File.ReadAllBytes(path));
    }


    /// <summary>رمز QR لمحفظة مكتب العملية — صفحة الدفع العامة (بلا حساب).</summary>
    [AllowAnonymous]
    [HttpGet("/pl/{token}/qr")]
    public async Task<IActionResult> Qr(string token, CancellationToken ct)
    {
        var link = await _db.PaymentLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Token == token, ct);
        if (link is null) return NotFound();
        var office = link.OfficeId is int id
            ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct)
            : null;
        return await QrResultAsync(office, ct);
    }

    /// <summary>
    /// QR مكتب: صورة المكتب المرفوعة إن وُجدت، وإلا رمز مولَّد من رابط/رقم دفع **هذا المكتب** وحده.
    /// (أمر المالك ١ يناير: QR المحفظة على صفحة الدفع وبطاقة الدفع.)
    /// </summary>
    private async Task<IActionResult> QrResultAsync(CodeBus.Core.Domain.Office? office, CancellationToken ct)
    {
        if (office is not null)
        {
            var file = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "pay-qr", $"office-{office.Id}.img");
            if (System.IO.File.Exists(file))
            {
                var bytes = await System.IO.File.ReadAllBytesAsync(file, ct);
                var mime = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? "image/png"
                         : (bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8) ? "image/jpeg" : "image/webp";
                Response.Headers["Cache-Control"] = "no-cache";
                return File(bytes, mime);
            }
            var uploaded = CodeBus.Core.Services.PayQrService.UploadedImageFor(office);
            if (!string.IsNullOrWhiteSpace(uploaded)) return Redirect(uploaded!);
        }
        var target = CodeBus.Core.Services.PayQrService.TargetFor(office);
        if (string.IsNullOrWhiteSpace(target)) return NotFound();
        Response.Headers["Cache-Control"] = "no-cache";
        return File(CodeBus.Core.Services.BusQrService.Png(target!, 12), "image/png");
    }

    [AllowAnonymous]
    [HttpGet("/pay/{token}")]
    public async Task<IActionResult> Index(string token, CancellationToken ct)
    {
        var office = string.IsNullOrWhiteSpace(token)
            ? null
            : await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.PayToken == token, ct);
        if (office is null) return NotFound();
        ViewData["Logo"] = LogoDataUri();
        return View(office);
    }

    /// <summary>
    /// البند ٨٠ — صفحة دفع الحجز التليفوني: يفتحها العميل من الرابط الذي أرسله الموظف.
    /// تعرض المبلغ المتبقي على التذكرة وبيانات دفع مكتبه، وتتيح له الإقرار بأنه حوّل.
    /// لا تُدخل مالًا بنفسها ولا تغيّر حالة التذكرة.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("/pl/{token}")]
    public async Task<IActionResult> Link(string token, CancellationToken ct)
    {
        var view = await new PaymentLinkService(_db, _clock, _audit).GetAsync(token, ct);
        if (view is null) return NotFound();
        ViewData["Logo"] = LogoDataUri();
        ViewData["Claimed"] = TempData["Claimed"] as string;
        // أمر المالك ٢:٣٣ ص: رابط إنستاباي على مستوى الشركة، ورابط المكتب يتقدّم عليه.
        ViewData["CompanyInstaPayLink"] = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyInstaPayLink, "", ct);
        ViewData["CompanyInstaPayAddress"] = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyInstaPayAddress, "", ct);
        ViewData["HasVodafoneQr"] = !string.IsNullOrWhiteSpace(
            await _settings.GetAsync(CodeBus.Core.Services.SettingsService.VodafoneQrFile, "", ct));
        ViewData["CompanyWallet"] = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyWallet, "", ct);
        return View(view);
    }

    /// <summary>
    /// معاينة صفحة الدفع (طلب المالك ١ يناير ٢٠٢٧): للمالك وحده، تعرض نفس قالب صفحة الدفع الحقيقية
    /// بمبلغ تجريبي على الشاشة فقط — لا تُنشئ رابطًا، ولا تكتب في قاعدة البيانات، ولا في الخزينة، ولا في اليومية.
    /// </summary>
    [HttpGet("/Pay/Preview")]
    public async Task<IActionResult> Preview(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return NotFound();   // لغيره: الصفحة غير موجودة
        // معاينة مكتب بعينه (?officeId=) أو المكتب الأكمل بياناتٍ للعرض.
        var office = officeId is int wanted
            ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == wanted, ct)
            : await _db.Offices.AsNoTracking()
                .OrderByDescending(o => o.WalletNumber != null && o.WalletNumber != "")
                .ThenBy(o => o.Id)
                .FirstOrDefaultAsync(ct);
        var now = _clock.UtcNow;
        var link = new PaymentLink
        {
            Id = 0, Token = "preview", TicketId = 0, Amount = 150m, OfficeId = office?.Id,
            CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(48), CreatedByUserId = actor.UserId, CreatedByName = actor.UserName
        };
        var ticket = new Ticket
        {
            Id = 0, TicketNumber = "—", PassengerName = "عميل تجريبي (معاينة)", PassengerPhone = "",
            Price = link.Amount, PaidAmount = 0m, Status = TicketStatus.Issued, OfficeId = office?.Id ?? 0
        };
        var view = new PaymentLinkView(link, ticket, null, office, now);
        ViewData["Logo"] = LogoDataUri();
        ViewData["CompanyInstaPayLink"] = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyInstaPayLink, "", ct);
        ViewData["CompanyInstaPayAddress"] = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyInstaPayAddress, "", ct);
        ViewData["HasVodafoneQr"] = !string.IsNullOrWhiteSpace(
            await _settings.GetAsync(CodeBus.Core.Services.SettingsService.VodafoneQrFile, "", ct));
        ViewData["CompanyWallet"] = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyWallet, "", ct);
        ViewData["Preview"] = true;
        return View("Link", view);
    }

    [AllowAnonymous]
    [HttpPost("/pl/{token}/claim")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> Claim(string token, string? note, string? method, decimal? declared, IFormFile? proof, CancellationToken ct)
    {
        // أمر المالك ١ يناير ٢٠٢٧: العميل يرفع صورة/ملف إثبات التحويل من نفس الصفحة.
        string? saved = null;
        if (proof is not null && proof.Length > 0)
        {
            var ext = Path.GetExtension(proof.FileName).ToLowerInvariant();
            var allowed = new[] { ".jpg", ".jpeg", ".png", ".webp", ".pdf", ".heic" };
            if (!allowed.Contains(ext))
            {
                TempData["Claimed"] = "صيغة الملف غير مدعومة — ارفع صورة (JPG/PNG) أو ملف PDF.";
                return Redirect($"/pl/{token}");
            }
            var dir = Path.Combine(_env.ContentRootPath ?? AppContext.BaseDirectory, "App_Data", "payment-proofs");
            Directory.CreateDirectory(dir);
            var name = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}{ext}";
            var full = Path.Combine(dir, name);
            using (var fs = System.IO.File.Create(full)) await proof.CopyToAsync(fs, ct);
            saved = name;
        }
        var clean = (method ?? "").Trim();
        if (clean is not ("wallet" or "instapay" or "transfer")) clean = "";
        var r = await new PaymentLinkService(_db, _clock, _audit).AttachProofAsync(token, note, saved, clean.Length == 0 ? null : clean, declared, ct);
        TempData["Claimed"] = r.Succeeded
            ? (saved is null ? "وصلنا إقرارك بالتحويل. المكتب سيراجع ويؤكّد الاستلام."
                             : "وصلنا إقرارك وصورة التحويل. المكتب سيراجع ويؤكّد الاستلام.")
            : r.Error;
        return Redirect($"/pl/{token}");
    }

    /// <summary>ورقة ٨٠ مم فيها رمز المكتب — تُطبع وتوضع على الكاشير.</summary>
    [Authorize]
    [RequireCapability(Capability.ManageOffices)]
    [HttpGet("/Offices/PaySheet/{id:int}")]
    public async Task<IActionResult> Sheet(int id, CancellationToken ct)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return NotFound();
        if (string.IsNullOrWhiteSpace(office.PayToken))
        {
            office.PayToken = Core.Services.OfficeService.NewPayToken();
            await _db.SaveChangesAsync(ct);
        }
        var url = $"{Request.Scheme}://{Request.Host}/pay/{office.PayToken}";
        ViewData["Logo"] = LogoDataUri();
        ViewData["Qr"] = Convert.ToBase64String(CodeBus.Web.Pdf.CodeBusPdf.QrPng(url));
        ViewData["PayUrl"] = url;
        return View(office);
    }

    /// <summary>صورة QR فودافون كاش للشركة — عامة لأن العميل يراها في صفحة الدفع بلا تسجيل.</summary>
    [AllowAnonymous]
    [HttpGet("/Pay/VodafoneQr")]
    public async Task<IActionResult> VodafoneQr(CancellationToken ct)
    {
        var set = await _settings.GetAsync(CodeBus.Core.Services.SettingsService.VodafoneQrFile, "", ct);
        if (string.IsNullOrWhiteSpace(set)) return NotFound();
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "pay-qr", "vodafone-qr.img");
        if (!System.IO.File.Exists(path)) return NotFound();
        var bytes = await System.IO.File.ReadAllBytesAsync(path, ct);
        var mime = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? "image/png"
                 : (bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8) ? "image/jpeg" : "image/webp";
        Response.Headers["Cache-Control"] = "no-cache";
        return File(bytes, mime);
    }

    /// <summary>باركود دفع المكتب — عام لأن العميل يفتح صفحة الدفع بلا تسجيل (أمر المالك ٤:١٠ ص).</summary>
    [AllowAnonymous]
    [HttpGet("/Pay/OfficeQr/{id:int}")]
    public async Task<IActionResult> OfficeQr(int id, CancellationToken ct)
    {
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return NotFound();
        return await QrResultAsync(office, ct);
    }
}
