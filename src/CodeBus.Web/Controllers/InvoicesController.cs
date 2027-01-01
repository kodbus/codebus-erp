using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>الفواتير الضريبية (البند ٣١): إصدار وطباعة فاتورة بيع مستقلة عن التذكرة.</summary>
[Authorize]
[RequireCapability(Capability.ViewTreasury)]
public class InvoicesController : Controller
{
    private readonly SalesInvoiceService _invoices;
    private readonly CreditNoteService _notes;
    private readonly SettingsService _settings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public InvoicesController(SalesInvoiceService invoices, CreditNoteService notes, SettingsService settings, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _invoices = invoices;
        _notes = notes;
        _settings = settings;
        _db = db;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["TaxPercent"] = await _invoices.DefaultTaxPercentAsync(ct);
        ViewData["VatAccountConfigured"] = await _invoices.VatAccountConfiguredAsync(ct);
        ViewData["CompanyTaxNumber"] = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        ViewData["CanIssue"] = Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        ViewData["OfficeId"] = actor.OfficeId;
        // عطب ٢٧ ديسمبر: المالك بلا مكتب مرتبط كان يحصل على officeId = 0 فترفض الفاتورة
        // («لا يمكنك إصدار فاتورة على مكتب آخر»). من يرى كل المكاتب يختار المكتب صراحةً.
        ViewData["CanChooseOffice"] = actor.SeesAllOffices;
        ViewData["Offices"] = await _db.Offices.AsNoTracking()
            .Where(o => o.IsActive).OrderBy(o => o.Name)
            .Select(o => new { o.Id, o.Name }).ToListAsync(ct);

        ViewData["Notes"] = await _notes.ListAsync(actor, ct);
        // قوائم الأسعار لكل عميل (البند ٣): نعرض للعميل أفضل نسبة تنطبق عليه — قائمته أو قائمة فئته.
        // قوائم الأسعار ميزة إضافية: إن تعذّرت قراءتها لا تُسقط شاشة الفواتير كلها.
        try
        {
            var customers = await _db.Customers.AsNoTracking().Where(c => c.IsActive)
                .OrderBy(c => c.FullName).Select(c => new { c.Id, c.FullName, c.Phone, c.CategoryId }).ToListAsync(ct);
            var lists = await _db.PriceLists.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct);
            ViewData["Customers"] = customers;
            ViewData["CustomerDiscounts"] = customers.ToDictionary(
                c => c.Id,
                c => lists.Where(l => l.CustomerId == c.Id ||
                                      (l.CustomerId == null && c.CategoryId != null && l.CustomerCategoryId == c.CategoryId))
                          .OrderByDescending(l => l.CustomerId != null).ThenByDescending(l => l.DiscountPercent)
                          .Select(l => (decimal?)l.DiscountPercent).FirstOrDefault() ?? 0m);
        }
        catch
        {
            ViewData["Customers"] = Array.Empty<object>();
            ViewData["CustomerDiscounts"] = new Dictionary<int, decimal>();
        }
        ViewData["InvoiceTemplate"] = await _settings.GetAsync(SettingsService.MsgTemplateInvoice, SettingsService.DefaultInvoiceTemplate, ct);
        return View(await _invoices.ListAsync(actor, ct));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int officeId, string? customerName, string? customerTaxNumber, string? customerPhone,
        decimal? taxPercent, string? note, string[]? lineDesc, decimal[]? lineQty, decimal[]? linePrice, decimal[]? lineDiscount,
        int? customerId, bool applyPriceList,
        CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var lines = new List<SalesInvoiceService.LineInput>();
        for (var i = 0; i < (lineDesc?.Length ?? 0); i++)
        {
            lines.Add(new SalesInvoiceService.LineInput
            {
                Description = lineDesc![i],
                Quantity = lineQty is not null && i < lineQty.Length ? lineQty[i] : 1,
                UnitPrice = linePrice is not null && i < linePrice.Length ? linePrice[i] : 0,
                Discount = lineDiscount is not null && i < lineDiscount.Length ? lineDiscount[i] : 0
            });
        }
        var targetOffice = actor.SeesAllOffices ? officeId : (actor.OfficeId ?? 0);
        var result = await _invoices.CreateAsync(actor, targetOffice, customerName, customerTaxNumber, customerPhone,
            lines, taxPercent, null, null, note, ct, customerId, applyPriceList);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"صدرت الفاتورة {result.Value!.Number} بإجمالي {Fmt.Money(result.Value.GrandTotal)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveNote(int officeId, string kind, int? invoiceId, string? customerName, decimal amount,
        string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var target = actor.SeesAllOffices ? officeId : (actor.OfficeId ?? 0);
        var result = await _notes.CreateAsync(actor, target, kind, invoiceId, customerName, amount, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"صدر {CodeBus.Core.Domain.CreditNote.KindName(kind)} {result.Value!.Number} بمبلغ {Fmt.Money(result.Value.Amount)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelNote(int id, string? reason, CancellationToken ct)
    {
        var result = await _notes.CancelAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُلغي الإشعار." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>ملف الفاتورة PDF — يُرسل عبر واتساب كملف وحده بلا أي نص (قاعدة المالك).</summary>
    public async Task<IActionResult> Pdf(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var inv = await _invoices.GetAsync(actor, id, ct);
        if (inv is null) return NotFound();
        var company = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        var phone = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        var taxNo = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        var showTax = await _settings.GetAsync(SettingsService.InvoiceShowTaxNumber, "1", ct) != "0";
        var showPhone = await _settings.GetAsync(SettingsService.InvoiceShowPhone, "1", ct) != "0";
        var showNote = await _settings.GetAsync(SettingsService.InvoiceShowNote, "1", ct) != "0";
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.Invoice(inv, company, phone, taxNo, showTax, showPhone, showNote);
        return File(bytes, "application/pdf", "invoice-" + inv.Number + ".pdf");
    }

    /// <summary>ملف الإشعار PDF — يُرسل عبر واتساب كملف وحده بلا أي نص (قاعدة المالك).</summary>
    public async Task<IActionResult> NotePdf(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var note = await _db.CreditNotes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
        if (note is null) return NotFound();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && note.OfficeId != oid) return NotFound();
        var company = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        var phone = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        var taxNo = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        var invNo = note.InvoiceId is int iid
            ? await _db.SalesInvoices.AsNoTracking().Where(i => i.Id == iid).Select(i => i.Number).FirstOrDefaultAsync(ct)
            : null;
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.CreditNote(note, company, phone, taxNo, invNo);
        return File(bytes, "application/pdf", "note-" + note.Number + ".pdf");
    }

    /// <summary>طباعة الإشعار الدائن/المدين كمستند A4 — لا حذف لأي مستند، والإلغاء يظهر على الورقة.</summary>
    public async Task<IActionResult> NotePrint(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var note = await _db.CreditNotes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
        if (note is null) return NotFound();
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && note.OfficeId != oid) return NotFound();
        ViewData["Company"] = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        ViewData["CompanyTaxNumber"] = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        ViewData["InvoiceNumber"] = note.InvoiceId is int iid
            ? await _db.SalesInvoices.AsNoTracking().Where(i => i.Id == iid).Select(i => i.Number).FirstOrDefaultAsync(ct)
            : null;
        return View(note);
    }

    /// <summary>نسخة ٨٠ ملم لطابعة الفواتير الحرارية — نفس بيانات الفاتورة بلا تغيير.</summary>
    public async Task<IActionResult> Print80(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var inv = await _invoices.GetAsync(actor, id, ct);
        if (inv is null) return NotFound();
        ViewData["Company"] = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        ViewData["CompanyTaxNumber"] = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        return View(inv);
    }

    public async Task<IActionResult> Print(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var inv = await _invoices.GetAsync(actor, id, ct);
        if (inv is null) return NotFound();
        ViewData["Company"] = await _settings.GetAsync(SettingsService.CompanyName, "كود باص", ct);
        ViewData["CompanyPhone"] = await _settings.GetAsync(SettingsService.CompanyPhone, "", ct);
        ViewData["CompanyTaxNumber"] = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        return View(inv);
    }
}
