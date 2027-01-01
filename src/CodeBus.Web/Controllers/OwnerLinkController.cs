using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// رابط دخول المالك (طلب المالك ١ يناير ٢٠٢٧): /owner/{token} يفتح جلسة المالك نفسه بصلاحيته الكاملة،
/// بلا اسم ولا كلمة سر. الرمز عشوائي طويل، يُحفظ مع من أنشأه ومتى، صالح ١٠ ساعات ويُرفض بعدها،
/// ويُدار من /Trainer عند المالك وحده. كل دخول يُسجَّل في التدقيق.
/// </summary>
public class OwnerLinkController : Controller
{
    private static readonly TimeSpan Life = TimeSpan.FromHours(10);

    private readonly OwnerLinkService _links;
    private readonly IAppClock _clock;
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;

    public OwnerLinkController(SettingsService settings, IAppClock clock, CodeBusDbContext db, AuditService audit)
    {
        _links = new OwnerLinkService(settings, clock);
        _clock = clock;
        _db = db;
        _audit = audit;
    }

    /// <summary>توليد رابط دخول المالك — من /Trainer، وللمالك وحده.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role != Role.Owner) return Forbid();
        var link = await _links.CreateAsync(actor.UserName, Life, ct);
        _audit.Log(actor, "توليد رابط دخول مالك", "OwnerLink", link.Token[..8] + "…",
            $"صالح حتى {link.ExpiresAtUtc:yyyy-MM-dd HH:mm} UTC");
        TempData["OwnerUrl"] = $"{Request.Scheme}://{Request.Host}/owner/{link.Token}";
        TempData["Success"] = "أُنشئ رابط دخول المالك — صالح ١٠ ساعات، ويُرفض بعدها.";
        return RedirectToAction("Index", "Trainer");
    }

    /// <summary>فتح جلسة المالك بالرابط — بلا اسم ولا كلمة سر. الصلاحية تُفحص في الخادم.</summary>
    [AllowAnonymous]
    [HttpGet("/owner/{token}")]
    public async Task<IActionResult> Enter(string token, CancellationToken ct)
    {
        var link = await _links.FindAsync(token, ct);
        if (link is null || !link.IsActive(_clock.UtcNow)) return View("~/Views/Trainer/Ended.cshtml");

        var owner = await _db.Users.Where(u => u.Role == Role.Owner).OrderBy(u => u.Id).FirstOrDefaultAsync(ct);
        if (owner is null) return View("~/Views/Trainer/Ended.cshtml");

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            owner.ToPrincipal("OwnerLink"),
            new AuthenticationProperties { ExpiresUtc = link.ExpiresAtUtc, IsPersistent = false, AllowRefresh = false });

        _audit.Log(null, "دخول برابط مالك", "User", owner.UserName,
            $"دخول بجلسة مالك كاملة عبر رابط أنشأه {link.CreatedBy} وينتهي {link.ExpiresAtUtc:yyyy-MM-dd HH:mm} UTC");
        await _db.SaveChangesAsync(ct);
        return RedirectToAction("Index", "Home");
    }
}
