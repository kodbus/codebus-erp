using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// صفحة تقييم الراكب العامة (أمر المالك ٢٥ ديسمبر): تُفتح من رمز QR على التذكرة بلا تسجيل دخول،
/// وفيها خمسة بنود: مكان مكتب الصعود · تقييم موظف الحجز · تقييم السائق · بيان شكوى · مسح التذكرة (للمشرف فقط).
/// لا يظهر على الصفحة اسم الراكب كاملًا ولا رقمه، ولا تُقبل تقييمات بعد ٧ أيام من الرحلة.
/// </summary>
[AllowAnonymous]
public class ReviewController : Controller
{
    private static readonly string[] AllowedPhotoExt = { ".jpg", ".jpeg", ".png", ".webp" };

    private readonly ReviewService _reviews;
    private readonly CodeBusDbContext _db;
    private readonly IWebHostEnvironment _env;

    public ReviewController(ReviewService reviews, CodeBusDbContext db, IWebHostEnvironment env)
    {
        _reviews = reviews;
        _db = db;
        _env = env;
    }

    [HttpGet("/Review/{token}")]
    public async Task<IActionResult> Index(string token, CancellationToken ct)
    {
        var info = await _reviews.PublicInfoAsync(token, ct);
        if (info is null) return NotFound();
        ViewData["Company"] = (await new SettingsService(_db).BrandAsync(ct)).Company;
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["ShowScan"] = User.Identity?.IsAuthenticated == true && Permissions.Has(actor.Role, Capability.ViewTrips);
        ViewData["Error"] = TempData["ReviewError"] as string;
        ViewData["Ok"] = TempData["ReviewOk"] as string;
        return View(info);
    }

    [HttpPost("/Review/{token}/employee")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Employee(string token, int rating, string? note, string? reviewerName,
        string? reviewerPhone, CancellationToken ct)
        => Back(token, await _reviews.SubmitEmployeeAsync(token, rating, note, reviewerName, reviewerPhone, ct));

    [HttpPost("/Review/{token}/driver")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Driver(string token, int rating, string? note, string? reviewerName,
        string? reviewerPhone, CancellationToken ct)
        => Back(token, await _reviews.SubmitDriverAsync(token, rating, note, reviewerName, reviewerPhone, ct));

    [HttpPost("/Review/{token}/complaint")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> Complaint(string token, string? text, string? reviewerName, string? reviewerPhone,
        IFormFile? photo, CancellationToken ct)
    {
        string? saved = null;
        if (photo is not null && photo.Length > 0)
        {
            if (photo.Length > 4 * 1024 * 1024)
            {
                TempData["ReviewError"] = "الصورة أكبر من ٤ ميجا — اختر صورة أصغر.";
                return RedirectToAction(nameof(Index), new { token });
            }
            var ext = Path.GetExtension(photo.FileName).ToLowerInvariant();
            if (!AllowedPhotoExt.Contains(ext))
            {
                TempData["ReviewError"] = "صيغة الصورة غير مدعومة — JPG أو PNG.";
                return RedirectToAction(nameof(Index), new { token });
            }
            var dir = Path.Combine(_env.ContentRootPath, "App_Data", "complaints");
            Directory.CreateDirectory(dir);
            saved = Guid.NewGuid().ToString("N") + ext;
            await using var fs = System.IO.File.Create(Path.Combine(dir, saved));
            await photo.CopyToAsync(fs, ct);
        }
        return Back(token, await _reviews.SubmitComplaintAsync(token, text, saved, reviewerName, reviewerPhone, ct));
    }

    private IActionResult Back(string token, OperationResult<TripReview> result)
    {
        TempData[result.Succeeded ? "ReviewOk" : "ReviewError"] =
            result.Succeeded ? "تم التسجيل — شكرًا لك، وصلتنا رسالتك." : result.Error;
        return RedirectToAction(nameof(Index), new { token });
    }

    /// <summary>صورة الشكوى — للمالك والمدير فقط.</summary>
    [Authorize]
    [HttpGet("/Review/Photo/{id:int}")]
    public async Task<IActionResult> Photo(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var row = await _db.TripReviews.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (string.IsNullOrWhiteSpace(row?.ComplaintPhoto)) return NotFound();
        var path = Path.Combine(_env.ContentRootPath, "App_Data", "complaints", row!.ComplaintPhoto!);
        if (!System.IO.File.Exists(path)) return NotFound();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var mime = ext is ".png" ? "image/png" : ext is ".webp" ? "image/webp" : "image/jpeg";
        return PhysicalFile(path, mime);
    }
}
