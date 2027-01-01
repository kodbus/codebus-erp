using Microsoft.EntityFrameworkCore;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>قطع الغيار والمخزن.</summary>
[Authorize]
public class PartsController : Controller
{
    private readonly PartService _parts;
    private readonly OfficeService _offices;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public PartsController(PartService parts, OfficeService offices, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _parts = parts;
        _offices = offices;
        _db = db;
        _clock = clock;
    }

    /// <summary>
    /// البند ١٥: طلب شراء جاهز بضغطة — كل قطعة عند حدها الأدنى أو تحته، بالكمية المقترحة وتقدير التكلفة.
    /// ورقة للطباعة أو التصدير؛ لا تشتري ولا تعدّل رصيدًا.
    /// </summary>
    [RequireCapability(Capability.ManageMaintenance)]
    /// <summary>الدفعة هـ: إضافة سعر مورد لقطعة (أو تحديث سعر مورد مسجّل).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSupplierPrice(int partId, string? supplierName, decimal unitPrice, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new PartPriceService(_db, _clock, new AuditService(_db, _clock)).SaveAsync(actor, partId, supplierName, unitPrice, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"حُفظ سعر {r.Value!.SupplierName} للصنف: {Fmt.Money(r.Value.UnitPrice)}." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// الدفعة هـ: جرد بالباركود — تُدخل العدّ (بمسح الباركود أو يدويًا) فتقارن الشاشة بالنظام،
    /// وتعرض الفرق وقيمته. لا تُعدّل أي رصيد: التسوية قرار المالك من زر «ضبط» القائم.
    /// </summary>
    public async Task<IActionResult> Count(string? scan, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var parts = await new PartService(_db, _clock, new AuditService(_db, _clock)).ListAsync(officeId, ct);
        ViewData["Parts"] = parts;
        ViewData["Scan"] = scan;
        return View();
    }

    /// <summary>نتيجة الجرد CSV: الفرق لكل صنف وقيمته (بلا أي تعديل رصيد).</summary>
    public async Task<IActionResult> CountCsv(string? counted, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var parts = await new PartService(_db, _clock, new AuditService(_db, _clock)).ListAsync(officeId, ct);
        var map = new Dictionary<int, int>();
        foreach (var pair in (counted ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split(':');
            if (kv.Length == 2 && int.TryParse(kv[0], out var id) && int.TryParse(kv[1], out var q)) map[id] = q;
        }
        var lines = StockCount.Build(parts, map);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(",", "الصنف", "الباركود", "في النظام", "المعدود", "الفرق", "سعر الوحدة", "قيمة الفرق"));
        foreach (var l in lines)
            sb.AppendLine(string.Join(",", Csv(l.Name), Csv(l.Barcode ?? ""), l.SystemQty, l.CountedQty, l.Diff,
                l.UnitPrice.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                l.DiffValue.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        var sum = StockCount.Summarize(lines);
        sb.AppendLine(string.Join(",", "الإجمالي", "", "", "", "", "", sum.NetValue.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", "stock-count.csv");
    }

    private static string Csv(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";

    public async Task<IActionResult> PurchaseRequest(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _parts.ListAsync(officeId, ct);
        var moves = await _parts.MovesAsync(2000, ct);
        var req = PurchaseRequestService.Build(all, moves, _clock.UtcNow);
        ViewData["At"] = Fmt.DateTime12(_clock.UtcNow);
        return View(req);
    }

    /// <summary>تصدير طلب الشراء CSV — نفس أرقام الشاشة.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> PurchaseRequestCsv(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _parts.ListAsync(officeId, ct);
        var moves = await _parts.MovesAsync(2000, ct);
        var req = PurchaseRequestService.Build(all, moves, _clock.UtcNow);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("الصنف,الكود,الرصيد,الحد الأدنى,الكمية المطلوبة,سعر الوحدة,التقدير,المورّد,آخر توريد,السبب");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var r in req.Rows)
            sb.AppendLine(string.Join(",", r.Name, r.Code ?? "", r.Quantity, r.MinQuantity, r.Suggested,
                r.UnitPrice.ToString("0.00", inv), r.EstimatedCost.ToString("0.00", inv),
                r.Supplier ?? "", r.LastInUtc?.ToString("yyyy-MM-dd") ?? "", r.Reason));
        sb.AppendLine(string.Join(",", "الإجمالي", "", "", "", req.PiecesCount, "", req.EstimatedTotal.ToString("0.00", inv), "", "", ""));
        return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"purchase-request-{Fmt.ToCairo(_clock.UtcNow):yyyyMMdd}.csv");
    }

    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> Index(string? f, string? q, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        ViewData["Scale"] = await new ScaleBarcodeService(_db, new SettingsService(_db)).ConfigAsync(ct);
        var all = await _parts.ListAsync(officeId, ct);
        var moves = await _parts.MovesAsync(200, ct);

        var filter = string.IsNullOrWhiteSpace(f) ? "all" : f!;
        var query = (q ?? string.Empty).Trim();
        var low = all.Where(p => p.Quantity <= p.MinQuantity).ToList();
        var list = (filter == "low" ? low : all.ToList());
        if (query.Length > 0)
            list = list.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                || (p.Code ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        list = list.OrderBy(p => p.Name).ToList();

        // الدفعة هـ: أسعار الموردين لكل صنف — الأرخص والفرق.
        ViewData["Prices"] = await new PartPriceService(_db, _clock, new AuditService(_db, _clock)).AllAsync(ct);
        var monthStart = Fmt.FromCairo(new DateTime(Fmt.ToCairo(_clock.UtcNow).Year, Fmt.ToCairo(_clock.UtcNow).Month, 1));
        var outThisMonth = moves.Where(m => m.Type == "out" && m.AtUtc >= monthStart)
            .Sum(m => (decimal)m.Quantity * (all.FirstOrDefault(p => p.Id == m.PartId)?.UnitPrice ?? 0));

        return View(new PartsViewModel
        {
            Parts = list,
            Moves = moves,
            CanManage = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance),
            CanManageMaint = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance),
            Filter = filter,
            Query = query,
            TotalCount = all.Count,
            LowCount = low.Count,
            StockValue = all.Sum(p => Math.Max(0, p.Quantity) * p.UnitPrice),
            OutThisMonth = outThisMonth
        });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string name, string? code, int quantity, decimal unitPrice, int minQuantity,
        string? trackingType, string? expiryDate, string? batchNumber, string? barcode, CancellationToken ct,
        string? unit = null, string? category = null, string? brand = null, int warrantyMonths = 0)
    {
        var result = await _parts.AddAsync(User.ToActor(Machine.Describe(HttpContext)), name, code, quantity, unitPrice, minQuantity, null,
            trackingType, expiryDate, batchNumber, barcode, ct, unit, category, brand, warrantyMonths);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? $"أُضيفت القطعة {result.Value!.Name}." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>ضبط مدة ضمان الصنف بالأشهر (أمر المالك ٢٥ ديسمبر) — من شاشة الضمان أو المخزون.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> WarrantyMonths(int partId, int months, string? back, CancellationToken ct)
    {
        var result = await _parts.SetWarrantyAsync(User.ToActor(Machine.Describe(HttpContext)), partId, months, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"ضمان «{result.Value!.Name}» صار {months} شهرًا."
            : result.Error;
        return Redirect(string.IsNullOrWhiteSpace(back) ? Url.Action(nameof(Index))! : back!);
    }

    [HttpGet]
    public async Task<IActionResult> Serials(int id, CancellationToken ct)
    {
        var part = await _db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (part is null) return NotFound();
        ViewData["Part"] = part;
        ViewData["Serials"] = await new SerialNumberService(_db, _clock).ListAsync(id, ct);
        return View();
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddSerials(int partId, string? serials, string? note, CancellationToken ct)
    {
        var (added, skipped, error) = await new SerialNumberService(_db, _clock).AddRangeAsync(partId, serials, note, ct);
        if (error is not null) TempData["Error"] = error;
        else TempData["Success"] = skipped > 0
            ? $"أُضيف {added} رقمًا، وتُخطّي {skipped} رقمًا مكررًا."
            : $"أُضيف {added} رقمًا تسلسليًا.";
        return RedirectToAction(nameof(Serials), new { id = partId });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SerialStatus(int id, int partId, string status, CancellationToken ct)
    {
        var ok = await new SerialNumberService(_db, _clock).SetStatusAsync(id, status, ct);
        TempData[ok ? "Success" : "Error"] = ok ? "تغيّرت حالة الرقم." : "تعذّر تغيير حالة الرقم.";
        return RedirectToAction(nameof(Serials), new { id = partId });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveScaleBarcode(bool enabled, int totalLength, string? prefix, int pluDigits, int valueDigits, string? valueKind, bool checkDigit, CancellationToken ct)
    {
        var svc = new ScaleBarcodeService(_db, new SettingsService(_db));
        await svc.SaveAsync(enabled, totalLength, prefix, pluDigits, valueDigits, valueKind, checkDigit, ct);
        TempData["Success"] = enabled ? "حُفظت صيغة باركود الميزان." : "باركود الميزان معطّل — لا يُقرأ ولا يُبنى.";
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(int partId, int toOfficeId, int quantity, string? note, CancellationToken ct)
    {
        var result = await _parts.TransferAsync(User.ToActor(Machine.Describe(HttpContext)), partId, toOfficeId, quantity, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? result.Value : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(int partId, int quantity, string? type, string? note, CancellationToken ct)
    {
        var result = await _parts.MoveAsync(User.ToActor(Machine.Describe(HttpContext)), partId, quantity, type, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حركة مخزن: {result.Value!.Name} — المتاح الآن {result.Value!.Quantity}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>البند ٤٣: جرد وتسوية — يُسجَّل الجرد الفعلي والفرق يُقيَّد حركة تسوية بسببه.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Adjust(int partId, int countedQuantity, string? reason, CancellationToken ct)
    {
        var result = await _parts.AdjustAsync(User.ToActor(Machine.Describe(HttpContext)), partId, countedQuantity, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّلت تسوية جرد «{result.Value!.Name}» — المتاح الآن {result.Value.Quantity}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }
}
