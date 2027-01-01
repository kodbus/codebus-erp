using System.Security.Claims;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// جلسة التدريب المؤقتة (أمر المالك ١ يناير): رابط موقّع يفتح جلسة باسم «مدرب — رابط مؤقت»
/// بلا اسم مستخدم ولا كلمة سر، صالحة ١٠ ساعات من التوليد، وتُرفض بعدها أو عند الإبطال.
/// الاسم المعروض «مدرب» فقط — لا يظهر اسم المالك ولا وسم «المالك» في أي شاشة أو تقرير أو طباعة.
/// </summary>
public class TrainerController : Controller
{
    public const string TokenClaim = "trainer_token";
    public const string ExpiryClaim = "trainer_exp";
    private static readonly TimeSpan Life = TimeSpan.FromHours(10);

    private readonly SettingsService _settings;
    private readonly IAppClock _clock;
    private readonly TrainerLinkService _links;

    public TrainerController(SettingsService settings, IAppClock clock)
    {
        _settings = settings;
        _clock = clock;
        _links = new TrainerLinkService(settings, clock);
    }

    /// <summary>شاشة المالك: توليد رابط تدريب وقائمة الروابط وحالتها.</summary>
    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Links"] = await _links.AllAsync(ct);
        return View();
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var link = await _links.CreateAsync(actor.UserName, Life, ct);
        TempData["TrainerUrl"] = $"{Request.Scheme}://{Request.Host}/trainer/{link.Token}";
        TempData["Success"] = "أُنشئ رابط تدريب صالح ١٠ ساعات — انسخه وأرسله للمدربين.";
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Revoke(string token, CancellationToken ct)
    {
        await _links.RevokeAsync(token, ct);
        TempData["Success"] = "أُبطل رابط التدريب — من كان داخله يخرج في أول طلب.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>فتح الجلسة بالرابط — بلا اسم ولا كلمة سر. المدة والصلاحية تُفحصان في الخادم.</summary>
    [AllowAnonymous]
    [HttpGet("/trainer/{token}")]
    public async Task<IActionResult> Enter(string token, CancellationToken ct)
    {
        var link = await _links.FindAsync(token, ct);
        if (link is null || !link.IsActive(_clock.UtcNow)) return View("Ended");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "trainer"),
            new(ClaimTypes.Name, "مدرب"),
            new(ClaimsExtensions.UserIdClaim, "0"),
            new(ClaimsExtensions.FullNameClaim, "مدرب"),
            new(ClaimsExtensions.RoleClaim, ((int)Role.Trainer).ToString()),
            new(ClaimsExtensions.OfficeIdClaim, ""),
            new(ClaimTypes.Role, Role.Trainer.ToString()),
            new("perm", ""),
            new("scope", ""),
            new("must_change", "0"),
            new(TokenClaim, link.Token),
            new(ExpiryClaim, Fmt.DateTime12(link.ExpiresAtUtc))
        };

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, "Trainer")),
            new AuthenticationProperties { ExpiresUtc = link.ExpiresAtUtc, IsPersistent = false, AllowRefresh = false });

        return RedirectToAction("Index", "Home");
    }

    [AllowAnonymous]
    [HttpGet("/trainer-ended")]
    public IActionResult Ended() => View();
}
