using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// «يوميّتي» (الفكرة ٣، أمر المالك ٢٧ ديسمبر): ما فعله الموظف اليوم بالترتيب الزمني — بسطوره وحده.
/// </summary>
[RequireCapability(Capability.ViewDashboard)]
public class MyDayController : Controller
{
    private readonly MyDayService _svc;

    public MyDayController(MyDayService svc) => _svc = svc;

    public async Task<IActionResult> Index(string? date, CancellationToken ct)
    {
        var userId = User.ToUserId() ?? 0;
        DateTime? day = DateTime.TryParse(date, out var d) ? d.Date : null;
        var items = await _svc.ForUserAsync(userId, day, ct);
        ViewData["Date"] = (day ?? Fmt.ToCairo(DateTime.UtcNow).Date).ToString("yyyy-MM-dd");
        ViewData["UserName"] = User.Identity?.Name ?? "";
        return View(items);
    }
}
