using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// صفحة تجربة مؤقتة (أمر المالك ٢:١٩ ص): يجرّب المالك روابط فتح تطبيقات المحفظة بضغطة،
/// ويخبرنا أي رقم فتح شاشة التحويل. لا تدّعي أيًا من هذه الروابط أنها تعمل — عرض فقط للمالك.
/// </summary>
[Authorize]
public class DevController : Controller
{
    private readonly CodeBusDbContext _db;
    public DevController(CodeBusDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> WalletTest(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role != Role.Owner) return NotFound();

        // لا نعرض رابط مكتب فحص/تجربة على أنه رابط الشركة (قاعدة: لا بيانات فحص على الحيّ).
        var realOffices = _db.Offices.AsNoTracking()
            .Where(o => o.InstaPayLink != null && o.InstaPayLink != ""
                        && !o.Name.Contains("فحص") && !o.Name.Contains("تجربة") && !o.Name.Contains("TEST"));
        var ipa = await realOffices.OrderBy(o => o.Id)
            .Select(o => new { o.InstaPayLink, o.Name }).FirstOrDefaultAsync(ct);
        ViewBag.InstaPayLink = ipa?.InstaPayLink;
        ViewBag.InstaPayOffice = ipa?.Name;
        var settings = HttpContext.RequestServices.GetService(typeof(CodeBus.Core.Services.SettingsService)) as CodeBus.Core.Services.SettingsService;
        ViewBag.CompanyIpa = settings is null ? "" : await settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyInstaPayLink, "", ct);
        ViewBag.CompanyIpaAddr = settings is null ? "" : await settings.GetAsync(CodeBus.Core.Services.SettingsService.CompanyInstaPayAddress, "", ct);
        return View();
    }
}
