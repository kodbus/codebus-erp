using CodeBus.Core.Data;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>
/// نقاط الركاب (قرار المالك ٢٥ ديسمبر): أرصدة النقاط، واستبدال ١٠ نقاط بكوبون خصم ٥٪ لمرة واحدة.
/// النقطة تُكتسب من التذكرة المدفوعة وتُعكس عند الإلغاء، وكل حركة بسطر تدقيق.
/// </summary>
[Authorize]
public class LoyaltyController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public LoyaltyController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    { _db = db; _audit = audit; _clock = clock; }

    private LoyaltyService Svc() => new(_db, _clock, _audit);

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await Svc().EnsureTablesAsync(ct);
        return View(await Svc().TopAsync(300, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Redeem(string? phone, CancellationToken ct)
    {
        var r = await Svc().RedeemAsync(phone, User.ToActor(Machine.Describe(HttpContext)), ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"صدر كوبون خصم {LoyaltyService.DiscountPercent}٪ لمرة واحدة بكود {r.Value} — يُدخل في خانة الكوبون عند البيع."
            : r.Error;
        return RedirectToAction(nameof(Index));
    }
}
