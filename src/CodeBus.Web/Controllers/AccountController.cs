using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

public class AccountController : Controller
{
    private readonly AuthService _auth;

    public AccountController(AuthService auth) => _auth = auth;

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction("Index", "Home");
        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken ct)
    {
        var result = await _auth.LoginAsync(model.UserName, model.Password, Machine.Describe(HttpContext), ct,
            HttpContext.Connection.RemoteIpAddress?.ToString());
        if (!result.Succeeded || result.Value is null)
        {
            ModelState.AddModelError(string.Empty, result.Error);
            return View(model);
        }

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            result.Value.ToPrincipal());

        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
            return Redirect(model.ReturnUrl);

        // حساب استيراد بتروآب لا يملك لوحة التحكم، فلا يُقذف إلى صفحة «غير مصرح» بعد الدخول.
        if (result.Value.Role == CodeBus.Core.Domain.Role.PetroAppImport) return RedirectToAction("Index", "Petroapp");

        // أمر المالك ٢٩ ديسمبر (300781604): بعد الدخول تُفتح «الرئيسية» — لا شاشة «اليوم».
        return RedirectToAction("Index", "Home");
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    /// <summary>
    /// أمر المالك ٣١ ديسمبر: «تغيير كلمة مرور المالك» — للمالك وحده.
    /// الحجب في الخادم على المسار كله: أي دور آخر (ولو كتب الرابط) يرد ٤٠٣.
    /// </summary>
    [Authorize]
    [HttpGet]
    public IActionResult OwnerPassword()
    {
        if (User.ToRole() != CodeBus.Core.Domain.Role.Owner)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return View("Denied");
        }
        return View(new ChangePasswordViewModel());
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OwnerPassword(ChangePasswordViewModel model, CancellationToken ct)
    {
        if (User.ToRole() != CodeBus.Core.Domain.Role.Owner)
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return View("Denied");
        }
        if (model.NewPassword != model.ConfirmPassword)
        {
            ModelState.AddModelError(string.Empty, "كلمتا المرور الجديدتان غير متطابقتين.");
            return View(model);
        }
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await _auth.ChangeOwnerPasswordAsync(actor, model.CurrentPassword, model.NewPassword, ct);
        if (!r.Succeeded)
        {
            ModelState.AddModelError(string.Empty, r.Error);
            return View(model);
        }
        TempData["Success"] = "تم تغيير كلمة مرور المالك. استخدم الكلمة الجديدة من الآن.";
        return RedirectToAction(nameof(OwnerPassword));
    }

    [Authorize]
    [HttpGet]
    public IActionResult ChangePassword() => View(new ChangePasswordViewModel());

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model, CancellationToken ct)
    {
        if (model.NewPassword != model.ConfirmPassword)
        {
            ModelState.AddModelError(string.Empty, "كلمتا المرور الجديدتان غير متطابقتين.");
            return View(model);
        }

        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _auth.ChangeOwnPasswordAsync(actor, model.CurrentPassword, model.NewPassword, ct);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error);
            return View(model);
        }

        // تجديد الكوكي بعد التغيير: يزول عنها علم «إلزام التغيير» فيعود الموظف لشاشاته.
        var refreshed = await _auth.FindByIdAsync(actor.UserId, ct);
        if (refreshed is not null)
            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                refreshed.ToPrincipal());

        TempData["Success"] = "تم تغيير كلمة المرور بنجاح.";
        return RedirectToAction("Index", "Home");
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Forgot() => View();

    /// <summary>
    /// شاشة «لا صلاحية» (فحص ٢٩ ديسمبر): تُرجع 403 صريحًا لا 200، ورسالة عربية واضحة.
    /// كل منع صلاحية في النظام يوجَّه هنا عبر AccessDeniedPath.
    /// </summary>
    [AllowAnonymous]
    public IActionResult Denied(string? returnUrl = null)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        ViewData["ReturnUrl"] = returnUrl;
        return View();
    }
}
