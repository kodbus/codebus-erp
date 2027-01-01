using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>طلب المالك ٢٦ ديسمبر: نجمة أمام كل شاشة تُعلّمها كمفضلة، محفوظة في حساب المستخدم.</summary>
[Authorize]
public class FavoritesController : Controller
{
    private readonly FavoritesService _fav;
    public FavoritesController(FavoritesService fav) => _fav = fav;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
        => Json(await _fav.GetAsync(User.ToActor(Machine.Describe(HttpContext)), ct));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(string controller, string action, string? label, CancellationToken ct)
        => Json(await _fav.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), controller ?? "", action ?? "", label ?? "", ct));
}
