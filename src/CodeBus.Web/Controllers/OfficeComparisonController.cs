using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>بند ١٠: لوحة مقارنة المكاتب أسبوعيًا (قراءة فقط).</summary>
[Authorize]
public class OfficeComparisonController : Controller
{
    private readonly OfficeComparisonService _svc;

    public OfficeComparisonController(OfficeComparisonService svc) => _svc = svc;

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(CancellationToken ct)
        => View(await _svc.BuildAsync(ct));
}
