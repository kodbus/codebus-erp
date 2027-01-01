using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>الشحنات بين المواقف.</summary>
[Authorize]
public class ShipmentsController : Controller
{
    private readonly ShipmentService _shipments;
    private readonly CustomerService _customers;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    private readonly BackupService? _backups;

    private readonly CodeBus.Core.Services.TripService _trips;

    public ShipmentsController(ShipmentService shipments, CustomerService customers,
        CodeBus.Core.Data.CodeBusDbContext db, SettingsService settings, IAppClock clock, AuditService audit,
        CodeBus.Core.Services.TripService trips, BackupService? backups = null)
    {
        _backups = backups;
        _shipments = shipments; _customers = customers; _db = db; _settings = settings; _clock = clock; _audit = audit;
        _trips = trips;
    }

    /// <summary>
    /// بوليصة الشحن PDF — للمشاركة على واتساب كملف وحده بلا نص (قاعدة المالك).
    /// </summary>
    [RequireCapability(Capability.ViewTickets)]

    /// <summary>رابط تتبع عام للشحنة (أمر المالك ٢٥ ديسمبر) — يُفتح بلا تسجيل دخول ويعرض الحالة بلا بيانات شخصية.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> TrackLink(int id, CancellationToken ct)
    {
        var svc = new ShipmentService(_db, _clock, _audit);
        var result = await svc.TrackTokenAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index));
        }
        return Redirect("/Track/" + result.Value);
    }

    /// <summary>
    /// أمر المالك ٣٠ ديسمبر: زر واتساب يرسل رابط التتبع للعميل.
    /// النص: سطر واحد «تتبع شحنتك رقم … — باسم: …» ثم الرابط. بلا هاتف ولا مبلغ ولا ملاحظة داخلية.
    /// إن كان هاتف المستلم مسجّلًا يُفتح على رقمه، وإلا يُفتح واتساب ليختار الموظف المحادثة.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> TrackWhatsApp(int id, CancellationToken ct)
    {
        var svc = new ShipmentService(_db, _clock, _audit);
        var result = await svc.TrackTokenAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index));
        }
        var s = await _db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();

        var link = $"{Request.Scheme}://{Request.Host}/Track/{result.Value}";
        var name = string.IsNullOrWhiteSpace(s.ReceiverName) ? "" : " — باسم: " + s.ReceiverName.Trim();
        var text = $"تتبع شحنتك رقم {s.Code}{name}\n{link}";

        // تحويل حذر: لا نرسل إلى رقم مخمّن. موبايل مصري ١١ رقمًا يبدأ 01 ← 20 + الباقي،
        // وأرضي ١٠ أرقام يبدأ 0 ← 20 + الباقي. وما لا يطابق ذلك يُفتح به واتساب ليختار الموظف المحادثة.
        var digits = (CodeBus.Core.Services.WhatsAppNumber.Normalize(s.ReceiverPhone ?? "") ?? "");
        if (digits.StartsWith("00")) digits = digits[2..];
        if (digits.Length == 11 && digits.StartsWith("01")) digits = "20" + digits[1..];
        else if (digits.Length == 10 && digits.StartsWith("0")) digits = "20" + digits[1..];
        var looksInternational = digits.Length >= 11 && digits.Length <= 15 && !digits.StartsWith("0");
        var url = looksInternational
            ? $"https://wa.me/{digits}?text={Uri.EscapeDataString(text)}"
            : $"https://wa.me/?text={Uri.EscapeDataString(text)}";
        return Redirect(url);
    }

    public async Task<IActionResult> Pdf(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _shipments.RecentAsync(500, officeId, ct);
        var s = all.FirstOrDefault(x => x.Id == id);
        if (s is null) return NotFound();
        var stations = await _db.Stations.AsNoTracking()
            .Where(st => (s.FromStationId != null && st.Id == s.FromStationId) || (s.ToStationId != null && st.Id == s.ToStationId))
            .Select(st => new { st.Id, st.Name }).ToListAsync(ct);
        var from = stations.FirstOrDefault(x => x.Id == s.FromStationId)?.Name;
        var to = stations.FirstOrDefault(x => x.Id == s.ToStationId)?.Name;
        var brand = await _settings.BrandAsync(ct);
        var slipUrl = Url.Action("Details", "Shipments", new { id = s.Id }, Request.Scheme);
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.ShipmentSlip(s, from, to, brand.Company, brand.Phone, slipUrl);
        return File(bytes, "application/pdf", "shipment-" + s.Code + ".pdf");
    }

    /// <summary>ملصق الشحنة (طلب المالك ٢٧ ديسمبر): ٥٠×٧٠ مم افتراضيًا، أو A4 بـ?format=a4.</summary>
    public async Task<IActionResult> Label(int id, string? format, string? style, bool mono = false, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _shipments.RecentAsync(500, officeId, ct);
        var s = all.FirstOrDefault(x => x.Id == id);
        if (s is null) return NotFound();
        var stations = await _db.Stations.AsNoTracking()
            .Where(st => (s.FromStationId != null && st.Id == s.FromStationId) || (s.ToStationId != null && st.Id == s.ToStationId))
            .Select(st => new { st.Id, st.Name }).ToListAsync(ct);
        var from = stations.FirstOrDefault(x => x.Id == s.FromStationId)?.Name;
        var to = stations.FirstOrDefault(x => x.Id == s.ToStationId)?.Name;
        var brand = await _settings.BrandAsync(ct);
        var url = Url.Action("Details", "Shipments", new { id = s.Id }, Request.Scheme);
        var a4 = string.Equals(format, "a4", StringComparison.OrdinalIgnoreCase);
        // ثلاثة تصاميم (طلب المالك ٢٧ ديسمبر): frame · band · ticket — ولكل واحد نسخة أسود للطباعة الحرارية.
        var chosen = (style ?? "frame").Trim().ToLowerInvariant();
        if (chosen is not ("frame" or "band" or "ticket")) chosen = "frame";
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.ShipmentLabelStyled(s, from, to, brand.Company, brand.Phone, url, chosen, mono, a4);
        return File(bytes, "application/pdf", "label-" + s.Code + ".pdf");
    }

    /// <summary>ورقة A4 بعدة ملصقات: ?ids=1,2,3 — لطابعة عادية بدل طابعة الملصقات.</summary>
    public async Task<IActionResult> Labels(string? ids, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var wanted = (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).Where(n => n > 0).ToHashSet();
        var all = await _shipments.RecentAsync(500, officeId, ct);
        var picked = all.Where(s => wanted.Contains(s.Id)).ToList();
        if (picked.Count == 0) return NotFound();
        var stations = await _db.Stations.AsNoTracking().Select(st => new { st.Id, st.Name }).ToListAsync(ct);
        string? Name(int? id) => id is null ? null : stations.FirstOrDefault(x => x.Id == id)?.Name;
        var brand = await _settings.BrandAsync(ct);
        var rows = picked.Select(s => (s, Name(s.FromStationId), Name(s.ToStationId))).ToList();
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.ShipmentLabelsSheet(rows, brand.Company, brand.Phone,
            s => Url.Action("Details", "Shipments", new { id = s.Id }, Request.Scheme) ?? string.Empty);
        return File(bytes, "application/pdf", "labels.pdf");
    }

    /// <summary>
    /// إيصال التسليم المطبوع (قرار المالك ٢٧ ديسمبر): يُطبع ويُوقَّع عند التسليم فقط،
    /// وفيه من استلم فعلًا ومتى وبيد أي موظف.
    /// </summary>
    public async Task<IActionResult> DeliverReceipt(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _shipments.RecentAsync(500, officeId, ct);
        var s = all.FirstOrDefault(x => x.Id == id);
        if (s is null) return NotFound();
        if (s.DeliveredAtUtc is null)
        {
            // بلا تحويل صامت (طلب المالك ٢٧ ديسمبر): صفحة تقول السبب بوضوح وترجع بزر واحد.
            var html = $@"<!doctype html><html lang=""ar"" dir=""rtl""><head><meta charset=""utf-8""><title>إيصال التسليم</title></head>
<body style=""font-family:system-ui,Segoe UI,Tahoma;background:#f6f7fb;color:#1f2937;padding:28px;text-align:center"">
<h2 style=""margin:0 0 10px"">إيصال التسليم يُطبع بعد التسليم فقط</h2>
<p>البوليصة <b>{System.Net.WebUtility.HtmlEncode(s.Code)}</b> لم تُسجَّل مسلَّمة بعد. سجّل التسليم من شاشة الشحنة ثم اطبع الإيصال.</p>
<p><a href=""/Shipments/Details/{s.Id}"" style=""display:inline-block;background:#E8920A;color:#fff;text-decoration:none;padding:10px 18px;border-radius:10px"">رجوع إلى الشحنة</a></p>
</body></html>";
            return Content(html, "text/html; charset=utf-8");
        }
        var stations = await _db.Stations.AsNoTracking()
            .Where(st => (s.FromStationId != null && st.Id == s.FromStationId) || (s.ToStationId != null && st.Id == s.ToStationId))
            .Select(st => new { st.Id, st.Name }).ToListAsync(ct);
        var from = stations.FirstOrDefault(x => x.Id == s.FromStationId)?.Name;
        var to = stations.FirstOrDefault(x => x.Id == s.ToStationId)?.Name;
        var brand = await _settings.BrandAsync(ct);
        var bytes = CodeBus.Web.Pdf.CodeBusPdf.ShipmentDeliveryReceipt(s, from, to, brand.Company, brand.Phone);
        return File(bytes, "application/pdf", "delivery-" + s.Code + ".pdf");
    }

    [RequireCapability(Capability.ViewTickets)]
    /// <summary>
    /// البند ٧٩ — نقاط استلام وتسليم الشحن في المدن (مش المكتب بس).
    /// شاشة مستقلة تُفتح من زر في شاشة الشحنات: إضافة/تعديل/تعطيل نقطة باسمها ومدينتها وعنوانها وتليفونها ومواعيدها.
    /// </summary>
    [RequireCapability(Capability.ViewTickets)]
    public async Task<IActionResult> Points(int? edit, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new ShippingPointService(_db, _clock, _audit);
        ViewBag.Stations = await _db.Stations.AsNoTracking().Where(s => s.IsActive)
            .OrderBy(s => s.Order).ThenBy(s => s.Name).ToListAsync(ct);
        ViewBag.Offices = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().Where(o => o.IsActive).ToListAsync(ct));
        ViewBag.CanManage = Permissions.Has(actor.Role, Capability.ManageOffices);
        ViewBag.Edit = edit is > 0
            ? (await svc.ListAsync(actor, null, includeInactive: true, ct)).FirstOrDefault(x => x.Id == edit)
            : null;
        return View(await svc.ListAsync(actor, null, includeInactive: true, ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePoint(int? id, string? name, int? stationId, string? address,
        string? phone, string? hours, string? contactName, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new ShippingPointService(_db, _clock, _audit)
            .SaveAsync(actor, id, name, stationId, address, phone, hours, contactName, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "حُفظت نقطة الشحن." : r.Error;
        return RedirectToAction(nameof(Points));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TogglePoint(int id, bool active, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new ShippingPointService(_db, _clock, _audit).SetActiveAsync(actor, id, active, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (active ? "شُغّلت النقطة." : "عُطّلت النقطة — تبقى في السجل ولا تُحذف.")
            : r.Error;
        return RedirectToAction(nameof(Points));
    }

    public async Task<IActionResult> Index(string? q, string? status, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var all = await _shipments.RecentAsync(200, officeId, ct);
        var text = (q ?? string.Empty).Trim();
        // تبويبات الحالة (أمر المالك ٣٠ ديسمبر): تصفية عرض فقط، لا تُخفي شيئًا من البيانات.
        var statusFilter = (status ?? string.Empty).Trim();
        if (statusFilter is "registered" or "loaded" or "arrived" or "delivered" or "problem")
        {
            all = all.Where(x => x.StatusCode == statusFilter).ToList();
        }
        else
        {
            statusFilter = string.Empty;
        }
        ViewData["StatusFilter"] = statusFilter;
        if (text.Length > 0)
        {
            all = all.Where(x =>
                (x.Code ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)
                || (x.SenderName ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)
                || (x.ReceiverName ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)
                || (x.SenderPhone ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)
                || (x.ReceiverPhone ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        ViewData["Query"] = text;
        // تنبيه (طلب المالك ٢٦ ديسمبر): طرود حُمّلت ولم تُسلَّم ورحلتها انطلقت بالفعل.
        ViewData["LateShipments"] = await new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit)
            .LateLoadedAsync(officeId, 200, ct);
        var upcoming = await _trips.SearchAsync(new CodeBus.Core.Services.TripQuery { Take = 40, FromUtc = DateTime.UtcNow.AddHours(-6) }, actor, ct);
        return View(new ShipmentsViewModel
        {
            Shipments = all,
            Stations = await _customers.StationsAsync(ct),
            Trips = upcoming,
            CanAdd = Permissions.Has(actor.Role, Capability.BookTicket)
        });
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string? senderName, string? senderPhone, string? receiverName, string? receiverPhone,
        int pieces, decimal amount, bool paid, int? fromStationId, int? toStationId, string? note,
        int? tripId, string? payerKind, decimal? fare, CancellationToken ct)
    {
        var result = await _shipments.AddAsync(User.ToActor(Machine.Describe(HttpContext)), senderName, senderPhone,
            receiverName, receiverPhone, pieces, amount, paid, fromStationId, toStationId, note, ct,
            tripId, payerKind, fare);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجلت الشحنة {result.Value!.Code}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// البند ١٢ (أمر المالك ٣٠ ديسمبر): نقل حالة الشحنة للخطوة التالية مع تسجيلها في تاريخ الحالات.
    /// لا قفز عشوائي ولا حذف: الحالة تتقدم بخطوة، و«مشكلة» تحتاج سببًا مكتوبًا.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> AdvanceStatus(int id, string? status, string? note, CancellationToken ct)
    {
        var r = await _shipments.AdvanceStatusAsync(User.ToActor(Machine.Describe(HttpContext)), id, status, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"صارت الشحنة «{Shipment.StatusName(r.Value!.Status)}» وسُجّلت في تاريخ الحالات."
            : r.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>البند ٦٤: تحميل الشحنة بمسح كودها.</summary>
    /// <summary>متابعة شحنة واحدة بتاريخها الكامل (طلب المالك ٢٦ ديسمبر): كل خطوة ووقتها ومن نفّذها.</summary>
    [RequireCapability(Capability.ViewTickets)]
    /// <summary>
    /// رابط دفع لبوليصة الشحن (أمر المالك ٤:٠٤ ص): يُنشئ رابط /pl/{token} بمبلغ الشحن المستحق.
    /// لا يغيّر أي منطق بيع أو محاسبة — عرض رابط فقط.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PayLink(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var clock = HttpContext.RequestServices.GetRequiredService<IAppClock>();
        var audit = HttpContext.RequestServices.GetRequiredService<AuditService>();
        var s = await _db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (s.IsPaid)
        {
            TempData["Error"] = "الشحنة مسددة بالكامل — لا رابط دفع عليها.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (s.OfficeId is int so && !actor.CanAccessOffice(so))
        {
            TempData["Error"] = "هذه الشحنة لمكتب آخر.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var r = await new CodeBus.Core.Services.PaymentLinkService(_db, clock, audit)
            .CreateFreeAsync(actor, s.OfficeId, s.ReceiverName, null, s.Amount, null, ct);
        if (!r.Succeeded)
        {
            TempData["Error"] = r.Error;
            return RedirectToAction(nameof(Details), new { id });
        }
        TempData["PayLinkUrl"] = $"{Request.Scheme}://{Request.Host}/pl/{r.Value!.Token}";
        TempData["Success"] = $"رابط دفع الشحنة جاهز للمبلغ {CodeBus.Core.Services.Fmt.Money(r.Value.Amount)} — صالح ٤٨ ساعة.";
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var s = await _db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        ViewData["Trip"] = s.LoadTripId is null ? null : await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == s.LoadTripId, ct);
        ViewData["Log"] = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Shipment" && a.EntityId == s.Code)
            .OrderBy(a => a.Id).ToListAsync(ct);
        // البند ١٢: تاريخ الحالات (يُقرأ من الجدول الجديد؛ وفارغ حتى أول تغيير حالة).
        ViewData["StatusHistory"] = await _shipments.StatusHistoryAsync(s.Id, ct);
        return View(s);
    }

    [RequireCapability(Capability.BookTicket)]
    /// <summary>تعديل بوليصة (طلب المالك ٢٧ ديسمبر): كل الحقول في شاشة واحدة، والمبطلَة لا تُعدَّل.</summary>
    [RequireCapability(Capability.BookTicket)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var s = await _db.Shipments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound();
        if (s.VoidedAtUtc is not null)
        {
            TempData["Error"] = "البوليصة مبطلَة — لا تُعدَّل.";
            return RedirectToAction(nameof(Details), new { id });
        }
        ViewData["Stations"] = await _customers.StationsAsync(ct);
        return View(s);
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, string? senderName, string? senderPhone, string? receiverName,
        string? receiverPhone, int? fromStationId, int? toStationId, int? pieces, decimal? amount, bool? paid,
        string? note, CancellationToken ct)
    {
        var result = await _shipments.UpdateAsync(User.ToActor(Machine.Describe(HttpContext)), id,
            senderName, senderPhone, receiverName, receiverPhone, fromStationId, toStationId, pieces, amount, paid, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُفظ تعديل البوليصة {result.Value!.Code} — وكل تغيير مسجَّل باسمك ووقته."
            : result.Error;
        return RedirectToAction(result.Succeeded ? nameof(Details) : nameof(Edit), new { id });
    }

    /// <summary>حذف بوليصة (طلب المالك ٢٧ ديسمبر): المالك وحده، بسبب مكتوب، وعكس المبلغ المدفوع، وسطر تدقيق يبقى.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, string? reason, CancellationToken ct)
    {
        // نسخة تلقائية قبل الحذف «بلا أثر» (قفل قاعدة البيانات، أمر المالك ٢٩ ديسمبر).
        try { await _backups?.CreateAutomaticAsync("قبل حذف بوليصة بلا أثر")!; } catch { }
        var result = await _shipments.DeleteAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُذفت البوليصة {result.Value} نهائيًا — بلا أثر وبلا سطر في سجل التدقيق."
            : result.Error;
        return RedirectToAction(result.Succeeded ? nameof(Index) : nameof(Details), new { id });
    }

    /// <summary>إبطال بوليصة (طلب المالك ٢٧ ديسمبر): سبب محفوظ، تخرج من العدّاد والقوائم، وتبقى أثرًا. لا حذف.</summary>
    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Void(int id, string? reason, CancellationToken ct)
    {
        var result = await _shipments.VoidAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"أُبطلت البوليصة {result.Value!.Code} — باقية كأثر، وخرجت من القوائم والعدّاد."
            : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Load(string? code, int? tripId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit).LoadByScanAsync(code, actor.UserName, tripId, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Deliver(int id, string? receivedByName, string? receivedByPhone,
        decimal? collectCash, decimal? collectWallet, decimal? collectInsta, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit);
        // تحصيل عند الاستلام (أمر المالك ٣٠ ديسمبر): يُقيَّد قبل التسليم حتى لا تُسلَّم بوليصة بمال ضائع.
        var messages = new List<string>();
        if ((collectCash ?? 0) + (collectWallet ?? 0) + (collectInsta ?? 0) > 0)
        {
            var (paid, payMsg) = await svc.CollectAsync(id, actor.UserName, collectCash ?? 0m, collectWallet ?? 0m,
                collectInsta ?? 0m, actor.UserId, ct);
            if (!paid)
            {
                TempData["Error"] = payMsg;
                return RedirectToAction(nameof(Index));
            }
            messages.Add(payMsg);
        }
        var (ok, message) = await svc.DeliverAsync(id, actor.UserName, receivedByName, receivedByPhone, ct);
        TempData[ok ? "Success" : "Error"] = ok
            ? (messages.Count > 0 ? message + " — " + string.Join(" · ", messages) : message)
            : message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Arrive(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit)
            .ArriveAsync(id, actor.UserName, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Problem(int id, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit)
            .ReportProblemAsync(id, actor.UserName, note, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResolveProblem(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit)
            .ResolveProblemAsync(id, actor.UserName, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.BookTicket)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UndoStatus(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new CodeBus.Core.Services.ShipmentTrackingService(_db, _clock, _audit).UndoAsync(id, reason ?? "", actor.UserName, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}
