using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>الموردون: سجل الموردين وأرصدتهم وكشف حساب كل مورد — كما في القديمة.</summary>
[Authorize]
public class SuppliersController : Controller
{
    private readonly SupplierService _suppliers;
    private readonly PurchaseInvoiceService _invoices;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public SuppliersController(SupplierService suppliers, PurchaseInvoiceService invoices, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _suppliers = suppliers;
        _invoices = invoices;
        _db = db;
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Notes"] = await _suppliers.RecentNotesAsync(60, ct);
        return View(await _suppliers.ListAsync(ct));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string name, string? kind, string? phone, string? note, CancellationToken ct)
    {
        var result = await _suppliers.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, kind, phone, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "حُفظ المورد." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Pay(int supplierId, decimal amount, string? method, string? note, CancellationToken ct)
    {
        var result = await _suppliers.PayAsync(User.ToActor(Machine.Describe(HttpContext)), supplierId, amount, method, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّلت دفعة {Fmt.Money(amount)} ونزلت من الخزينة." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>كشف حساب المورد: فواتيره ودفعاته ورصيده.</summary>
    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Statement(int id, CancellationToken ct)
    {
        var rows = await _suppliers.ListAsync(ct);
        var row = rows.FirstOrDefault(r => r.Id == id);
        if (row is null) return NotFound();
        var invoices = (await _invoices.ListAsync(ct)).Where(i => i.Supplier == row.Name).ToList();
        ViewData["Invoices"] = invoices;
        var payments = await _db.SupplierPayments.AsNoTracking().Where(p => p.SupplierId == id)
            .OrderBy(p => p.Date).ToListAsync(ct);
        ViewData["Payments"] = payments;
        // كشف حساب بالرصيد الجاري كما في القديمة: فواتير (مدين) ودفعات (دائن).
        var ledger = new List<(string Date, string Text, decimal Debit, decimal Credit)>();
        foreach (var i in invoices.Where(x => !x.Cancelled))
            ledger.Add((i.Date, "فاتورة شراء " + i.Number, i.Total, 0m));
        foreach (var i in invoices.Where(x => x.Cancelled))
        {
            ledger.Add((i.Date, "فاتورة ملغاة " + i.Number, i.Total, 0m));
            ledger.Add((i.Date, "قيد عكسي · إلغاء فاتورة " + i.Number, 0m, i.Total));
        }
        foreach (var p in payments)
            ledger.Add((p.Date, "دفعة" + (string.IsNullOrWhiteSpace(p.Note) ? "" : " · " + p.Note), 0m, p.Amount));
        // إشعارات المورد (البند ٤١) داخل الكشف: الدائن دائن (يُنقص المستحق) والمدين مدين (يزيده)، والملغى يظهر بقيد عكسي.
        var supplierNotes = await _suppliers.NotesAsync(id, ct);
        foreach (var n in supplierNotes.Where(x => !x.Cancelled))
        {
            var label = "إشعار " + SupplierNote.KindName(n.Kind) + " · " + n.Reason;
            if (n.Kind == "debit") ledger.Add((n.Date, label, n.Amount, 0m));
            else ledger.Add((n.Date, label, 0m, n.Amount));
        }
        foreach (var n in supplierNotes.Where(x => x.Cancelled))
        {
            var label = "إشعار ملغى (" + SupplierNote.KindName(n.Kind) + ") · " + n.Reason;
            if (n.Kind == "debit") { ledger.Add((n.Date, label, n.Amount, 0m)); ledger.Add((n.Date, "قيد عكسي · إلغاء إشعار", 0m, n.Amount)); }
            else { ledger.Add((n.Date, label, 0m, n.Amount)); ledger.Add((n.Date, "قيد عكسي · إلغاء إشعار", n.Amount, 0m)); }
        }
        var ordered = ledger.OrderBy(x => x.Date, StringComparer.Ordinal).ToList();
        var running = new List<(string Date, string Text, decimal Debit, decimal Credit, decimal Balance)>();
        var run = 0m;
        foreach (var l in ordered) { run += l.Debit - l.Credit; running.Add((l.Date, l.Text, l.Debit, l.Credit, run)); }
        ViewData["Ledger"] = running;
        return View(row);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Note(int supplierId, string? kind, decimal amount, string? date, string? reason, CancellationToken ct)
    {
        var result = await _suppliers.AddNoteAsync(User.ToActor(Machine.Describe(HttpContext)), supplierId, kind, amount, date, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل إشعار {CodeBus.Core.Domain.SupplierNote.KindName(result.Value!.Kind)} بمبلغ {Fmt.Money(result.Value.Amount)}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelNote(int id, CancellationToken ct)
    {
        var result = await _suppliers.CancelNoteAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "أُلغي الإشعار بقيد عكسي (بلا حذف)." : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
