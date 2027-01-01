using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>فواتير المشتريات: كل فاتورة تُثبَّت على المورد، وتُلغى بقيد عكسي.</summary>
[Authorize]
public class PurchaseInvoicesController : Controller
{
    private readonly PurchaseInvoiceService _invoices;
    private readonly SupplierService _suppliers;
    private readonly AccountingService _accounting;

    public PurchaseInvoicesController(PurchaseInvoiceService invoices, SupplierService suppliers, AccountingService accounting)
    {
        _invoices = invoices;
        _suppliers = suppliers;
        _accounting = accounting;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Suppliers"] = await _suppliers.ListAsync(ct);
        ViewData["Accounts"] = AccountingService.Accounts;
        return View(await _invoices.ListAsync(ct));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int supplierId, string? number, string? date, string? kind, string? accountCode,
        decimal total, string? note, CancellationToken ct)
    {
        var result = await _invoices.AddAsync(User.ToActor(Machine.Describe(HttpContext)), supplierId, number, date, kind, accountCode, total, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظت الفاتورة." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var result = await _invoices.CancelAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُلغيت الفاتورة بقيد عكسي." : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
