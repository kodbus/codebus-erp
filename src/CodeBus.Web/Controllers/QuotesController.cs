using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>عروض الأسعار (البند ٣٧): إصدار وطباعة وتحويل إلى فاتورة ضريبية.</summary>
[Authorize]
[RequireCapability(Capability.ViewTreasury)]
public class QuotesController : Controller
{
    private readonly QuoteService _quotes;
    private readonly SalesInvoiceService _invoices;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public QuotesController(QuoteService quotes, SalesInvoiceService invoices, SettingsService settings,
        CodeBus.Core.Data.CodeBusDbContext db)
    {
        _quotes = quotes;
        _invoices = invoices;
        _settings = settings;
        _db = db;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["TaxPercent"] = await _invoices.DefaultTaxPercentAsync(ct);
        ViewData["CanIssue"] = Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        ViewData["OfficeId"] = actor.OfficeId;
        // عطب ٢٧ ديسمبر: من يرى كل المكاتب وبلا مكتب مرتبط كان يُرسل مكتب 0 فتُرفض الوثيقة — يختار المكتب صراحةً.
        ViewData["CanChooseOffice"] = actor.SeesAllOffices;
        ViewData["Offices"] = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct))
            .Select(o => new { o.Id, o.Name }).ToList();
        return View(await _quotes.ListAsync(actor, ct));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int officeId, string? customerName, string? customerPhone, decimal? taxPercent,
        string? validUntil, string? note, string[]? lineDesc, decimal[]? lineQty, decimal[]? linePrice, decimal[]? lineDiscount,
        CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var lines = new List<QuoteService.QuoteLineInput>();
        for (var i = 0; i < (lineDesc?.Length ?? 0); i++)
        {
            lines.Add(new QuoteService.QuoteLineInput
            {
                Description = lineDesc![i],
                Quantity = lineQty is not null && i < lineQty.Length ? lineQty[i] : 1,
                UnitPrice = linePrice is not null && i < linePrice.Length ? linePrice[i] : 0,
                Discount = lineDiscount is not null && i < lineDiscount.Length ? lineDiscount[i] : 0
            });
        }
        var target = actor.SeesAllOffices ? officeId : (actor.OfficeId ?? 0);
        var result = await _quotes.CreateAsync(actor, target, customerName, customerPhone, lines, taxPercent, validUntil, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"صدر عرض السعر {result.Value!.Number} بإجمالي {Fmt.Money(result.Value.GrandTotal)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Convert(int id, CancellationToken ct)
    {
        var result = await _quotes.ConvertAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُوِّل العرض إلى الفاتورة {result.Value!.Number} بإجمالي {Fmt.Money(result.Value.GrandTotal)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, string? reason, CancellationToken ct)
    {
        var result = await _quotes.CancelAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُلغي العرض." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>ملف عرض السعر PDF — يُرسل عبر واتساب كملف وحده بلا أي نص (قاعدة المالك).</summary>
    public async Task<IActionResult> Pdf(int id, CancellationToken ct)
    {
        var quote = await _quotes.GetAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        if (quote is null) return NotFound();
        var company = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        var phone = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.Quote(quote, company, phone);
        return File(bytes, "application/pdf", "quote-" + quote.Number + ".pdf");
    }

    public async Task<IActionResult> Print(int id, CancellationToken ct)
    {
        var quote = await _quotes.GetAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        if (quote is null) return NotFound();
        ViewData["Company"] = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        return View(quote);
    }
}
