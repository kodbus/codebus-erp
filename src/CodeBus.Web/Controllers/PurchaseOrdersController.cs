using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٤٠: أوامر الشراء واستلامها — أمر يسبق فاتورة المورد، والاستلام يُغلقه.</summary>
[Authorize]
public class PurchaseOrdersController : Controller
{
    private readonly PurchaseOrderService _orders;
    private readonly SupplierService _suppliers;

    public PurchaseOrdersController(PurchaseOrderService orders, SupplierService suppliers)
    {
        _orders = orders;
        _suppliers = suppliers;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Suppliers"] = await _suppliers.ListAsync(ct);
        ViewData["CanEdit"] = Permissions.Has(User.ToActor(Machine.Describe(HttpContext)).Role, Capability.AddTreasuryEntry);
        return View(await _orders.ListAsync(ct));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int supplierId, string? date, string? expectedDate, decimal total, string? note, CancellationToken ct)
    {
        var result = await _orders.AddAsync(User.ToActor(Machine.Describe(HttpContext)), supplierId, date, expectedDate, total, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"صدر أمر الشراء {result.Value!.Number} بإجمالي {Fmt.Money(result.Value.Total)}." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Receive(int id, CancellationToken ct)
    {
        var result = await _orders.ReceiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"استُلم أمر الشراء {result.Value!.Number}." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var result = await _orders.CancelAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُلغي أمر الشراء {result.Value!.Number} بقيد عكسي (بلا حذف)." : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
