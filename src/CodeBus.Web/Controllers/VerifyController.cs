using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تحقّق من مستند (أمر المالك ٢٧ ديسمبر، الفكرة ٦): يُكتب رقم المستند ورقم التحقق المطبوع عليه،
/// فتقول الشاشة «صحيح» أو «غير صحيح» مع السبب. لا تعرض بيانات شخصية: النوع والتاريخ والحالة فقط.
/// </summary>
[RequireCapability(Capability.ViewTickets)]
public class VerifyController : Controller
{
    private readonly CodeBusDbContext _db;

    public VerifyController(CodeBusDbContext db) => _db = db;

    public IActionResult Index() => View(null);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(string? number, string? code, CancellationToken ct)
    {
        var result = await VerificationService.VerifyAsync(_db, number, code, ct);
        ViewData["Number"] = number;
        ViewData["Code"] = code;
        return View(result);
    }
}
