using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

[Authorize]
public class SubscriptionsController : Controller
{
    private readonly SubscriptionService _subs;

    public SubscriptionsController(SubscriptionService subs) => _subs = subs;

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        return View(new SubscriptionsViewModel
        {
            Subscriptions = await _subs.ListAsync(actor, ct),
            Packages = await _subs.ListPackagesAsync(actor, ct),
            CanSell = Permissions.Has(actor.Role, Capability.BookTicket),
            CanFinance = Permissions.Has(actor.Role, Capability.AddTreasuryEntry)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Sell(SellSubscriptionRequest model, CancellationToken ct)
    {
        var result = await _subs.SellAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تم بيع الاشتراك · {model.Trips} رحلة حتى {Fmt.Date(result.Value!.EndDate)}"
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePackage(int id, PackageRequest model, CancellationToken ct)
    {
        var result = await _subs.SavePackageAsync(User.ToActor(Machine.Describe(HttpContext)), id, model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (id > 0 ? "تم تعديل الباقة." : "تمت إضافة الباقة.")
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, bool refund, string? reason, CancellationToken ct)
    {
        var result = await _subs.CancelAsync(User.ToActor(Machine.Describe(HttpContext)), id, refund, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (result.Value!.Status == "refunded"
                ? $"تم إلغاء الاشتراك وردّ {Fmt.Money(result.Value.RefundAmount)}."
                : "تم إلغاء الاشتراك بلا ردّ.")
            : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
