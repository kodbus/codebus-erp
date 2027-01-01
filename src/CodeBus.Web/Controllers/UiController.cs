using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>طلب المالك ٢٦ ديسمبر: تغيير حجم خط الواجهة فورًا وحفظه في الحساب.</summary>
[Authorize]
public class UiController : Controller
{
    private readonly UiPrefsService _prefs;
    public UiController(UiPrefsService prefs) => _prefs = prefs;

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FontScale(int level, CancellationToken ct)
    {
        var saved = await _prefs.SetLevelAsync(User.ToActor(Machine.Describe(HttpContext)), level, ct);
        return Json(new { level = saved, scale = UiPrefsService.ScaleOf(saved), name = UiPrefsService.NameOf(saved) });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> NavState(string? closed, CancellationToken ct)
    {
        var list = (closed ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var saved = await _prefs.SetNavClosedAsync(User.ToActor(Machine.Describe(HttpContext)), list, ct);
        return Json(new { closed = saved });
    }
}
