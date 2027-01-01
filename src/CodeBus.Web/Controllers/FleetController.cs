using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
[RequireCapability(Capability.ViewFleet)]
public class FleetController : Controller
{
    private readonly FleetService _fleet;
    private readonly OfficeService _offices;
    private readonly TripService _trips;
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;

    private readonly CodeBus.Core.Services.ETrackService _etrack;
    private readonly CodeBus.Core.Services.ETrackSettingsService _etrackSettings;
    private readonly PreventiveService _preventive;
    private readonly TireService _tires;

    public FleetController(FleetService fleet, OfficeService offices, TripService trips, CodeBusDbContext db, IAppClock clock, SettingsService settings,
        CodeBus.Core.Services.ETrackService etrack, CodeBus.Core.Services.ETrackSettingsService etrackSettings,
        PreventiveService preventive, TireService tires)
    {
        _fleet = fleet;
        _offices = offices;
        _trips = trips;
        _db = db;
        _clock = clock;
        _settings = settings;
        _etrack = etrack;
        _etrackSettings = etrackSettings;
        _preventive = preventive;
        _tires = tires;
    }

    /// <summary>
    /// حذف حافلة بأمر المالك (٢٩ ديسمبر): تُفحص سجلاتها أولًا. خالية ⇒ حذف حقيقي بسطر تدقيق،
    /// وعليها أي سجل ⇒ إيقاف فقط ويُعاد العدّ. لا يُحذف سجل تابع في أي حال.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveBus(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var svc = new FleetBusRemovalService(_db, _clock, new AuditService(_db, _clock));
        var result = await svc.RemoveAsync(actor, id, reason, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index));
        }
        var v = result.Value!;
        TempData[v.Deleted ? "Success" : "Error"] = v.Deleted
            ? $"حُذفت الحافلة {v.BusNumber} ({v.Plate}) — كانت بلا أي سجل، وسطر التدقيق مكتوب."
            : $"لم تُحذف الحافلة {v.BusNumber} ({v.Plate}) لأن عليها سجلات — أُوقفت. التفصيل: {v.Footprint.Summary}";
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Index(string? tab, string? tfilter, CancellationToken ct)
    {
        // أمر المالك ٢٨ ديسمبر: لا تبويب «صيانة» في صفحة الأسطول — كل ما يخص الصيانة في شاشة الصيانة.
        // الروابط القديمة ?tab=maint تُحوَّل إلى الشاشة الجديدة بدل أن تُفقد.
        if (tab == "maint") return Redirect("/Fleet/Maintenance");
        // قرار المالك ٣٠ ديسمبر: صفحة الأسطول بعرض الشاشة كاملًا بلا الشريط الجانبي، ليدخل جدول الحافلات
        // بكل أعمدته (الحالة · الوقود · تكلفة الصيانة) بلا سحب أفقي ولا دمج أعمدة. هذه الصفحة وحدها.
        ViewData["BodyClass"] = "wide-page";
        var view = await BuildFleetViewAsync(tab, tfilter, ct);
        return View(view);
    }

    /// <summary>بناء نموذج الأسطول — يستخدمه تبويب الأسطول وشاشة الصيانة (قسم التذاكر والأنواع).</summary>
    private async Task<FleetViewModel> BuildFleetViewAsync(string? tab, string? tfilter, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        // أمر المالك ٢٨ ديسمبر: نفس العطل ثلاث مرات على نفس الحافلة خلال ٣٠ يومًا ⇒ «هذه الحافلة تحتاج فحصًا لا إصلاحًا».
        ViewBag.RepeatFaults = await tickets.RepeatFaultsAsync(actor, 30, 3, ct);
        var view = new FleetViewModel
        {
            Buses = await _fleet.ListBusesAsync(actor, null, ct),
            Drivers = await _fleet.ListDriversAsync(actor, null, ct),
            Offices = await _offices.ListAsync(true, ct),
            Maintenance = await _fleet.ListMaintenanceAsync(actor, null, ct),
            Fuel = await _fleet.ListFuelAsync(actor, null, ct),
            Trips = await _trips.SearchAsync(new TripQuery { Take = 60 }, actor, ct),
            Tab = tab is "fuel" ? tab : "buses",
            CanManage = Permissions.Has(actor.Role, Capability.ManageFleet),
            CanManageMaint = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance),
            IsOwner = actor.Role == Role.Owner
        };
        // التبليغ المبكر (الدفعة ب): موعد أقرب رحلة مجدولة لكل حافلة، واسم السائق المُبلِّغ.
        var nowUtc = _clock.UtcNow;
        view.NextTripByBus = await _db.Trips.AsNoTracking()
            .Where(t => t.Status == TripStatus.Scheduled && t.DepartureAtUtc >= nowUtc && t.BusId != null)
            .GroupBy(t => t.BusId!.Value)
            .Select(g => new { BusId = g.Key, At = g.Min(t => t.DepartureAtUtc) })
            .ToDictionaryAsync(x => x.BusId, x => x.At, ct);
        view.DriverNames = await _db.Drivers.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.FullName, ct);
        // استهلاك الوقود لتر/١٠٠كم لكل حافلة (فكرة المالك): الحساب في FuelEfficiency ليُختبر بلا قاعدة.
        // الإبطال بدل الحذف: التعبئات الملغاة لا تدخل حساب لتر/١٠٠كم.
        view.FuelPer100 = FuelEfficiency.Compute(view.Fuel.Where(f => !f.IsVoided).ToList(), id =>
        {
            var bus = view.Buses.FirstOrDefault(b => b.Id == id);
            if (bus is null) return "حافلة #" + id;
            return string.IsNullOrWhiteSpace(bus.PlateNumber) ? bus.Number : bus.PlateNumber!;
        }).Select(r => new FuelPer100Row(r.Bus, r.Litres, r.Km, r.Per100, r.LastPer100, r.Alert)).ToList();

        // تذاكر الصيانة (البند ١٣): القائمة والتحليلات وقطع المخزون لصرفها.
        var filter = tfilter is "open" or "closed" ? tfilter : "all";
        var allTickets = await tickets.ListAsync(actor, null, null, ct);
        view.TicketFilter = filter;
        view.TicketsOpen = allTickets.Count(t => t.Status == MaintenanceTicketStatus.Open);
        view.TicketsClosed = allTickets.Count(t => t.Status == MaintenanceTicketStatus.Closed);
        view.TicketsInProgress = allTickets.Count(t => t.Status == MaintenanceTicketStatus.InProgress);
        view.Tickets = filter == "open" ? allTickets.Where(t => t.Status == MaintenanceTicketStatus.Open).ToList()
            : filter == "closed" ? allTickets.Where(t => t.Status == MaintenanceTicketStatus.Closed).ToList()
            : filter == "progress" ? allTickets.Where(t => t.Status == MaintenanceTicketStatus.InProgress).ToList()
            : allTickets;
        view.TicketSummary = await tickets.SummaryAsync(actor, ct);
        view.FaultSummary = await tickets.FaultSummaryAsync(actor, ct);
        view.Parts = await _db.Parts.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name).ToListAsync(ct);
        view.MaintTypes = await MaintTypesAsync(ct);
        view.FaultTypes = await FaultTypesAsync(ct);
        view.Technicians = await TechniciansAsync(ct);
        var all = await _settings.AllAsync(ct);
        view.KmAlert = ParseInt(all, SettingsService.FleetKmAlert, 5000);
        view.KmPerLitre = ParseInt(all, SettingsService.FleetKmPerLitre, 0);
        view.DocAlertDays = ParseInt(all, SettingsService.FleetDocAlertDays, 30);
        view.Alerts = await BuildAlertsAsync(view, ct);
        // لوحة الأسطول (البند ١٨): عدّادات نظرة واحدة.
        view.DocAlerts = view.Alerts.Count(a => a.Kind == "مستند");
        view.MaintAlerts = view.Alerts.Count(a => a.Kind is "صيانة" or "كيلومترات");
        view.PartsAlerts = view.Alerts.Count(a => a.Kind == "مخزون");
        view.RenewalsOpen = (await _fleet.ListRenewalRequestsAsync(actor, ct)).Count(r => r.Status == CodeBus.Core.Domain.RenewalStatus.Open);
        return view;
    }

    /// <summary>تقرير الصيانة لكل حافلة ولكل نوع عطل (أمر المالك ٢٥ ديسمبر) — قراءة فقط.</summary>
    /// <summary>
    /// ضمان قطع الغيار (أمر المالك ٢٥ ديسمبر): ما زال تحت الضمان، والأعطال المتكررة
    /// (نفس القطعة على نفس المركبة) قبل انتهاء ضمان الصرف الأول.
    /// </summary>
    /// <summary>
    /// الصيانة الوقائية (أمر المالك ٢٨ ديسمبر، البنود ١–٣): جدول كل حافلة بالأصناف والدورات،
    /// ولوحة «ما يستحق هذا الأسبوع» مرتبة بالأولوية، مع تسجيل التنفيذ.
    /// </summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> Preventive(CancellationToken ct)
    {
        await _preventive.EnsureTableAsync(ct);
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var plans = await _preventive.ListAsync(actor, null, ct);
        var due = await _preventive.DueThisWeekAsync(actor, ct);
        var buses = await _fleet.ListBusesAsync(actor, null, ct);
        ViewData["Due"] = due;
        ViewData["Buses"] = buses;
        ViewData["Items"] = CodeBus.Core.Domain.PreventiveItems.All;
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageFleet);
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        ViewData["WarnKm"] = PreventiveService.WarnKm;
        ViewData["WarnDays"] = PreventiveService.WarnDays;
        // الدفعة هـ: خطة الزيوت السنوية على التقويم (من دورات بنود الزيت نفسها).
        var busNames = buses.ToDictionary(b => b.Id, b => b.Number);
        var year = _clock.UtcNow.Year;
        ViewData["OilYear"] = year;
        ViewData["OilRows"] = OilPlan.Rows(plans, busNames, year, _clock.UtcNow);
        ViewData["OilEntries"] = OilPlan.Entries(plans, busNames, year, _clock.UtcNow);
        return View(plans);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> SavePreventive(int id, int busId, string? itemType, int kmInterval, int daysInterval, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _preventive.SaveAsync(actor, id, busId, itemType, kmInterval, daysInterval, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "حُفظ بند الصيانة الوقائية." : result.Error;
        return RedirectToAction(nameof(Preventive));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> DonePreventive(int id, int? odometerKm, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _preventive.MarkDoneAsync(actor, id, odometerKm, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "سُجِّل التنفيذ اليوم." : result.Error;
        return RedirectToAction(nameof(Preventive));
    }

    /// <summary>
    /// البند ٩: بلاغ عطل من الميدان — صفحة بزر واحد لمن يرى الرحلات (سائق/مشرف)،
    /// ومعها صورة أو تسجيل صوتي، ويُفتح أمر شغل فورًا.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Report(int? busId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var buses = await _fleet.ListBusesAsync(actor, null, ct);
        ViewData["Buses"] = buses;
        ViewData["BusId"] = busId;
        ViewData["FaultTypes"] = MaintenanceTicket.FaultTypes;
        ViewData["Drivers"] = (await _fleet.ListDriversAsync(actor, null, ct)).Where(d => d.IsActive)
            .OrderBy(d => d.FullName).ToList();
        return View();
    }

    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReportFault(int busId, string? faultType, string? description, string? reportedByName, int? driverId,
        IFormFile? media, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var path = await SaveFaultMediaAsync(media, ct);
        var svc = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await svc.ReportFromFieldAsync(actor, busId, faultType, description, reportedByName, path, driverId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"وصل البلاغ — فُتح أمر شغل {result.Value!.Number}. المسؤول يراه في شاشة الصيانة."
            : result.Error;
        return RedirectToAction(nameof(Report));
    }

    /// <summary>يحفظ صورة أو تسجيل البلاغ ويُرجع اسم الملف، أو null إن لم يُرفق شيء.</summary>
    private static async Task<string?> SaveFaultMediaAsync(IFormFile? media, CancellationToken ct, string folder = "faults")
    {
        if (media is null || media.Length <= 0 || media.Length > 12 * 1024 * 1024) return null;
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", folder);
        System.IO.Directory.CreateDirectory(dir);
        var ext = System.IO.Path.GetExtension(media.FileName);
        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 6) ext = ".bin";
        var name = "fault-" + Guid.NewGuid().ToString("N") + ext;
        try
        {
            await using var fs = System.IO.File.Create(System.IO.Path.Combine(dir, name));
            await media.CopyToAsync(fs, ct);
            return name;
        }
        catch { return null; }
    }

    /// <summary>إخفاء بلاغ عطل من القوائم بلا حذف (الدفعe ب) — المالك وحده.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> HideFault(int ticketId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock)).HideReportAsync(actor, ticketId, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "أُخفي البلاغ من القوائم — وبقي في السجل." : r.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>إظهار بلاغ مخفي (المالك وحده).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnhideFault(int ticketId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock)).UnhideReportAsync(actor, ticketId, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "أُظهر البلاغ." : r.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>
    /// الدفعة ج: فتح أمر شغل من تنبيه الصيانة بضغطة واحدة (وقائية مستحقة أو إطار مستحق).
    /// </summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenFromAlert(int busId, string? maintType, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock))
            .OpenFromAlertAsync(actor, busId, maintType, reason, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"فُتح أمر شغل {r.Value!.Number} من التنبيه." : r.Error;
        return RedirectToAction(nameof(Maintenance));
    }

    /// <summary>
    /// الدفعة ج: «تم الإصلاح» من جوال الميكانيكي — ملاحظة وصورة، والتذكرة تصير «قيد العمل» لينظرها المسؤول.
    /// </summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RepairDone(int ticketId, string? note, IFormFile? media, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var path = await SaveFaultMediaAsync(media, ct, "repairs");
        var r = await new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock))
            .MarkRepairedAsync(actor, ticketId, note, path, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"سُجّل الإصلاح على تذكرة {r.Value!.Number} — المسؤول يراجعها ويغلقها." : r.Error;
        return RedirectToAction(nameof(Maintenance));
    }

    /// <summary>
    /// الدفعة ج: كارت الحافلة — كل ملف الحافلة في شاشة واحدة: حالتها اليوم، تذاكرها،
    /// وقائيتها وإطاراتها المستحقة، آخر صيانة، وتكلفة ١٢ شهرًا.
    /// </summary>
    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> BusCard(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bus is null) return NotFound();
        if (!actor.CanAccessOffice(bus.OfficeId)) return Forbid();

        var tickets = await _db.MaintenanceTickets.AsNoTracking()
            .Where(t => t.BusId == id && t.HiddenAtUtc == null).OrderByDescending(t => t.Id).Take(50).ToListAsync(ct);
        var since = _clock.UtcNow.AddMonths(-12);
        var spend12 = tickets.Where(t => t.OpenedAtUtc >= since).Sum(t => t.TotalCost);
        ViewData["Bus"] = bus;
        ViewData["Tickets"] = tickets;
        ViewData["OpenTickets"] = tickets.Count(t => t.Status != MaintenanceTicketStatus.Closed);
        ViewData["Spend12"] = spend12;
        ViewData["Due"] = (await _preventive.DueThisWeekAsync(actor, ct)).Where(d => d.BusId == id).ToList();
        ViewData["Tires"] = (await _tires.DueAsync(actor, ct)).Where(d => d.BusId == id).ToList();
        var maintAll = (await _fleet.ListMaintenanceAsync(actor, null, ct)).Where(m => m.BusId == id).ToList();
        ViewData["LastMaint"] = maintAll.OrderByDescending(m => m.Id).Take(5).ToList();
        ViewData["Interval"] = MaintenanceInterval.Compute(maintAll);
        ViewData["MaintTab"] = "today";
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        return View();
    }

    /// <summary>إلغاء تذكرة صيانة بقيد عكسي — لا محو: الأصل يبقى والتذكرة تخرج من القوائم.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelTicket(int ticketId, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock))
            .CancelWithReversalAsync(actor, ticketId, reason, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"أُلغيت تذكرة {r.Value!.Number} بقيد عكسي — الأصل محفوظ في اليومية."
            : r.Error;
        return RedirectToAction(nameof(Maintenance));
    }

    /// <summary>الدفعة هـ: يضبط المالك الحد الشهري لكل حافلة وحد اعتماده فوق مبلغ.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMaintPolicy(decimal? monthlyLimit, decimal? ownerApprovalOver, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "هذه السياسة يضبطها المالك وحده.";
            return RedirectToAction(nameof(Maintenance));
        }
        await _settings.SetAsync(MaintenancePolicy.MonthlyLimitKey, (monthlyLimit ?? 0m).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), ct);
        await _settings.SetAsync(MaintenancePolicy.OwnerApprovalKey, (ownerApprovalOver ?? 0m).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), ct);
        TempData["Success"] = "حُفظت السياسة: الحد الشهري لكل حافلة وحد اعتماد المالك.";
        return RedirectToAction(nameof(Maintenance));
    }

    /// <summary>الدفعة د: صورة QR لحافلة — تفتح كارت الحافلة على الجوال بمسح واحد.</summary>
    [RequireCapability(Capability.ViewFleet)]
    public IActionResult BusQr(int id)
    {
        var baseUrl = $"{Request.Scheme}://{Request.Host}";
        var png = BusQrService.Png(BusQrService.UrlFor(baseUrl, id));
        return File(png, "image/png");
    }

    /// <summary>الدفعة د: ورقة ملصقات QR لكل حافلات الأسطول للطباعة واللصق على الزجاج.</summary>
    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> BusQrSheet(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var buses = await _fleet.ListBusesAsync(actor, null, ct);
        ViewData["Buses"] = buses.Where(b => b.IsActive).OrderBy(b => b.Number).ToList();
        ViewData["BaseUrl"] = $"{Request.Scheme}://{Request.Host}";
        ViewData["MaintTab"] = "today";
        return View();
    }

    /// <summary>الدفعة ج: ورقة أمر شغل للطباعة — تفاصيل التذكرة والقطع وخطوط التوقيع.</summary>
    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> WorkOrder(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var t = await _db.MaintenanceTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!actor.CanAccessOffice(t.OfficeId)) return Forbid();
        t.Parts = await _db.MaintenanceTicketParts.AsNoTracking().Where(p => p.TicketId == id).OrderBy(p => p.Id).ToListAsync(ct);
        ViewData["Ticket"] = t;
        ViewData["Bus"] = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == t.BusId, ct);
        ViewData["Office"] = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == t.OfficeId, ct);
        return View();
    }

    /// <summary>سجل الإطارات (البندان ٧–٨): إطارًا بإطار بالموضع والتركيب والكيلومتر والنقشة،
    /// وتنبيه العمر، وتدوير المواضع، وتقرير استهلاك كل حافلة.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> Tires(int? busId, CancellationToken ct)
    {
        await _tires.EnsureTableAsync(ct);
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var tires = await _tires.ListAsync(actor, busId, true, ct);
        var buses = await _fleet.ListBusesAsync(actor, null, ct);
        ViewData["Buses"] = buses;
        ViewData["Positions"] = CodeBus.Core.Domain.TirePositions.All;
        ViewData["Due"] = await _tires.DueAsync(actor, ct);
        ViewData["Consumption"] = await _tires.ConsumptionAsync(actor, ct);
        ViewData["LifeKm"] = await _tires.LifeKmAsync(ct);
        ViewData["TreadWarn"] = TireService.TreadWarnMm;
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageFleet);
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        ViewData["BusId"] = busId;
        return View(tires);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> InstallTire(int busId, string? serialNumber, string? position, string? brand,
        string? size, int installedKm, decimal? treadDepthMm, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _tires.InstallAsync(actor, busId, serialNumber, position, brand, size, installedKm, treadDepthMm, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجِّل الإطار {result.Value!.SerialNumber} على {result.Value.Position}." : result.Error;
        return RedirectToAction(nameof(Tires));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> RotateTire(int id, string? position, int? odometerKm, CancellationToken ct)
    {
        var result = await _tires.RotateAsync(User.ToActor(Machine.Describe(HttpContext)), id, position, odometerKm, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "دُوِّر الإطار." : result.Error;
        return RedirectToAction(nameof(Tires));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> TreadTire(int id, decimal treadDepthMm, CancellationToken ct)
    {
        var result = await _tires.CheckTreadAsync(User.ToActor(Machine.Describe(HttpContext)), id, treadDepthMm, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "سُجِّل قياس النقشة." : result.Error;
        return RedirectToAction(nameof(Tires));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> RemoveTire(int id, string? reason, int? odometerKm, CancellationToken ct)
    {
        var result = await _tires.RemoveAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, odometerKm, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُزيل الإطار مع حفظ سجله." : result.Error;
        return RedirectToAction(nameof(Tires));
    }

    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> Warranty(int? officeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // أمر المالك ٢٧ ديسمبر: «المكتب ليس له علاقة بالصيانة وقطع الغيار» — لا فلترة بالمكتب هنا.
        // القيم القديمة للمكتب في القاعدة تبقى كما هي، تُخفى من الواجهة فقط.
        var svc = new PartWarrantyService(_db, _clock);
        ViewData["Parts"] = await new PartService(_db, _clock, new AuditService(_db, _clock)).ListAsync(null, ct);
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageFleet);
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        var model = new PartWarrantyViewModel
        {
            UnderWarranty = await svc.UnderWarrantyAsync(null, ct),
            Repeats = await svc.RepeatsAsync(null, ct)
        };
        return View(model);
    }

    [RequireCapability(Capability.ManageMaintenance)]
    /// <summary>
    /// شاشة الصيانة الموحّدة — تبويب «اليوم» (أمر المالك ٢٨ ديسمبر: «الصيانة كلها داخل شاشة الصيانة»).
    /// مؤشرات في نظرة واحدة: جاهزية الأسطول · المتأخر · هذا الأسبوع · التذاكر المفتوحة · القطع تحت الحد.
    /// قراءة فقط.
    /// </summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> Maintenance(int? bus, int page = 1, CancellationToken ct = default)
    {
        // أمر المالك ٢٨ ديسمبر: شاشة الصيانة ست صفحات متتابعة بترتيب سير العمل.
        ViewData["MaintPage"] = page is >= 1 and <= 6 ? page : 1;
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var now = _clock.UtcNow;

        var buses = await _db.Buses.AsNoTracking()
            .Where(b => b.IsActive && (officeId == null || b.OfficeId == officeId))
            .Select(b => new { b.Id, b.Number, b.OdometerKm, b.OfficeId, b.SeatCapacity }).ToListAsync(ct);
        var busIds = buses.Select(b => b.Id).ToList();

        // المصدر الواحد للتذاكر المفتوحة: يستبعد الملغى (المخفي) كما تفعل صفحة «تذاكر الصيانة».
        var openTickets = (await new CodeBus.Core.Services.MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock))
            .OpenTicketsAsync(actor, busIds, ct)).ToList();
        var downBusIds = openTickets.Select(t => t.BusId).Distinct().ToList();

        var dueThisWeek = await _preventive.DueThisWeekAsync(actor, ct);
        var overdue = dueThisWeek.Count(d => d.State == PreventiveService.State.Overdue);
        var tiresDue = (await _tires.DueAsync(actor, ct)).Count;
        var lowParts = (await new PartService(_db, _clock, new AuditService(_db, _clock)).ListAsync(officeId, ct))
            .Count(p => p.MinQuantity > 0 && p.Quantity <= p.MinQuantity);

        ViewData["MaintTab"] = "today";
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        // عيب أبلغ عنه المالك ٢٨ ديسمبر: «جاهزية الأسطول ٦ / ٥» — البسط أكبر من المقام.
        // السبب: تذاكر مفتوحة لحافلات خارج نطاق هذه الشاشة كانت تُطرح من عدد أقل. الآن نطرح فقط ما هو داخل النطاق.
        var downInScope = buses.Count(b => downBusIds.Contains(b.Id));
        ViewData["Ready"] = Math.Max(0, buses.Count - downInScope);
        ViewData["Total"] = buses.Count;
        ViewData["ReadyMeaning"] = "حافلات جاهزة الآن من أصل الحافلات النشطة في نطاقك";
        ViewData["DownBuses"] = buses.Where(b => downBusIds.Contains(b.Id)).Select(b => b.Number).ToList();
        ViewData["OpenTickets"] = openTickets.Count;
        ViewData["DueWeek"] = dueThisWeek.Count;
        ViewData["Overdue"] = overdue;
        ViewData["TiresDue"] = tiresDue;
        ViewData["LowParts"] = lowParts;
        ViewData["DueList"] = dueThisWeek.Take(12).ToList();
        // الدفعة ج: «مهام اليوم» — كل ما ينتظر فعلًا اليوم، وبضغطة واحدة يُفتح أمر شغل أو يُعلَن الإصلاح.
        ViewData["DueAll"] = dueThisWeek.ToList();
        // أمر المالك ٢٨ ديسمبر: «إجراءات الصيانة» مرتّبة، وآخر تنفيذها من مصدر واحد يجمع التذاكر وسجلات الأسطول.
        // الترتيب الثابت كما أمر المالك ٢٨ ديسمبر: التسعة بترتيبها، ثم أي بند أضافه المالك بـ«توليد بند».
        var allTypes = (await MaintTypesAsync(ct)).ToList();
        var procTypes = new List<MaintTypeRow>();
        foreach (var d in BusMaintenance.DefaultTypes)
            if (allTypes.FirstOrDefault(t => t.Name == d.Name) is { } hit) procTypes.Add(hit);
        procTypes.AddRange(allTypes.Where(t => BusMaintenance.DefaultTypes.All(d => d.Name != t.Name)));
        var feed = new CodeBus.Core.Services.MaintenanceFeedService(_db);
        var lastMap = await feed.LastDoneByTypeAsync(busIds, ct);
        var recentLogs = await feed.RecentBusLogsAsync(busIds, 15, ct);
        ViewData["BusMaintLogs"] = recentLogs
            .Select(r => (Bus: buses.FirstOrDefault(b => b.Id == r.BusId)?.Number ?? "—", r.Type, r.Date))
            .ToList();
        // نقل قسمَي «أنواع الصيانة ومدتها» و«إعدادات الصيانة والتنبيهات» إلى شاشة الصيانة (أمر المالك ٢٨ ديسمبر).
        ViewData["MaintTypes"] = await MaintTypesAsync(ct);
        var maintSettings = await _settings.AllAsync(ct);
        ViewData["KmAlert"] = ParseInt(maintSettings, SettingsService.FleetKmAlert, 0);
        ViewData["KmPerLitre"] = ParseInt(maintSettings, SettingsService.FleetKmPerLitre, 0);
        ViewData["DocAlertDays"] = ParseInt(maintSettings, SettingsService.FleetDocAlertDays, 30);
        // أمر المالك ٢٨ ديسمبر: قسم التذاكر وأنواع الأعطال والفنيين انتقل من تبويب الأسطول إلى هنا.
        ViewData["FleetModel"] = await BuildFleetViewAsync("maint", null, ct);
        // «＋ توليد بند» للمالك والمدير فقط (أمر المالك ٢٨ ديسمبر) — يُخفى عن الموظف ويُرفض في السيرفر.
        ViewData["CanGenerateItem"] = actor.Role is Role.Owner or Role.Manager or Role.Trainer;
        // قائمة فحص الحافلة: الحافلة المختارة وبنودها التسعة بحالتها (آخر سجل · القادم · معرّف السجل للتعديل والحذف).
        var checkBusId = bus ?? buses.FirstOrDefault()?.Id ?? 0;
        var checkBusLogs = checkBusId == 0 ? new List<BusMaintenance>()
            : await _db.BusMaintenances.AsNoTracking()
                .Where(m => m.BusId == checkBusId && m.VoidedAtUtc == null)
                .OrderByDescending(m => m.Date).ThenByDescending(m => m.Id).ToListAsync(ct);
        ViewData["CheckBusId"] = checkBusId;
        ViewData["CheckBuses"] = buses.Select(b => (b.Id, b.Number)).ToList();
        ViewData["CheckRows"] = procTypes.Select(t =>
        {
            var last = checkBusLogs.FirstOrDefault(l => l.Type == t.Name);
            return (t.Name, t.Days, LastId: last?.Id, LastDate: last?.Date,
                    NextDate: last?.Date is DateTime d ? d.AddDays(t.Days) : (DateTime?)null);
        }).ToList();

        var odoRows = await _db.FuelLogs.AsNoTracking()
            .Where(f => busIds.Contains(f.BusId) && f.VoidedAtUtc == null && f.OdometerKm != null && f.OdometerKm > 0)
            .GroupBy(f => f.BusId)
            .Select(g => new { BusId = g.Key, Km = g.Max(x => x.OdometerKm) })
            .ToListAsync(ct);
        var currentKm = new Dictionary<int, int>();
        foreach (var r in odoRows) if (r.Km is > 0) currentKm[r.BusId] = r.Km!.Value;
        foreach (var b in buses) if (!currentKm.ContainsKey(b.Id) && b.OdometerKm is > 0) currentKm[b.Id] = b.OdometerKm!.Value;
        var svcRows = await _db.BusMaintenances.AsNoTracking()
            .Where(m => busIds.Contains(m.BusId) && m.VoidedAtUtc == null && m.OdometerKm != null && m.OdometerKm > 0)
            .Select(m => new { m.BusId, m.Type, m.Date, m.OdometerKm })
            .ToListAsync(ct);
        var serviceKm = svcRows.GroupBy(x => (x.BusId, x.Type))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Date).First().OdometerKm!.Value);
        ViewData["Procedures"] = procTypes.Select((t, i) =>
        {
            var last = lastMap.TryGetValue(t.Name, out var d) ? d : (DateTime?)null;
            var daysLeft = last is DateTime ld ? (int)Math.Round((ld.AddDays(t.Days) - now).TotalDays) : (int?)null;
            var busKm = buses.Select(b => new CodeBus.Core.Services.MaintKmPlan.BusKm(
                b.Id, b.Number,
                currentKm.TryGetValue(b.Id, out var ck) ? ck : (int?)null,
                serviceKm.TryGetValue((b.Id, t.Name), out var sk) ? sk : (int?)null)).ToList();
            var plan = CodeBus.Core.Services.MaintKmPlan.Compute(t.Km, busKm, daysLeft);
            var kmLate = plan.Reason is CodeBus.Core.Services.MaintKmPlan.LateKm or CodeBus.Core.Services.MaintKmPlan.LateBoth;
            return new CodeBus.Web.Models.MaintProcRow(i + 1, t.Name, t.Days, t.Km, last, daysLeft,
                plan.BusNumber, plan.CurrentKm, plan.NextKm, plan.KmLeft, plan.Reason, kmLate, daysLeft is < 0, plan.KmBasisDays);
        }).ToList();

        ViewData["OpenTicketList"] = openTickets.OrderBy(t => t.OpenedAtUtc).ToList();
        ViewData["TiresDueList"] = (await _tires.DueAsync(actor, ct)).ToList();
        ViewData["TodayBuses"] = buses.ToDictionary(b => b.Id, b => b.Number);
        // الدفعة د: مؤشر جاهزية الأسطول — نسبة + سبب توقف كل حافلة بتذكيرها.
        // الدفعة هـ: الحد الشهري لكل حافلة + حد اعتماد المالك.
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var monthCosts = await _db.MaintenanceTickets.AsNoTracking()
            .Where(t => busIds.Contains(t.BusId) && t.OpenedAtUtc >= monthStart && t.HiddenAtUtc == null)
            .Select(t => new { t.BusId, Cost = t.LaborCost + t.PartsCost + t.DocsCost })
            .ToListAsync(ct);
        var polSettings = await _settings.AllAsync(ct);
        var monthlyLimit = MaintenancePolicy.ParseLimit(polSettings.TryGetValue(MaintenancePolicy.MonthlyLimitKey, out var ml) ? ml : null);
        var ownerThreshold = MaintenancePolicy.ParseLimit(polSettings.TryGetValue(MaintenancePolicy.OwnerApprovalKey, out var ot) ? ot : null);
        ViewData["MonthlyLimit"] = monthlyLimit;
        ViewData["OwnerThreshold"] = ownerThreshold;
        ViewData["MonthlyStatus"] = MaintenancePolicy.Evaluate(
            buses.Select(b => (b.Id, b.Number)), monthlyLimit, monthCosts.Select(c => (c.BusId, c.Cost)));
        ViewData["CanSetPolicy"] = actor.Role == Role.Owner;
        ViewData["ReadyPct"] = buses.Count == 0 ? 100 : (int)Math.Round(100.0 * (buses.Count - downBusIds.Count) / buses.Count);
        // الدفعة هـ: بديل مقترح لكل حافلة متوقفة (نفس المكتب، مقاعد كافية، غير متوقفة).
        var fleetAll = await _db.Buses.AsNoTracking().Where(b => b.IsActive).ToListAsync(ct);
        var downSet = downBusIds.ToHashSet();
        ViewData["Alternatives"] = buses.Where(b => downSet.Contains(b.Id)).ToDictionary(
            b => b.Id,
            b => BusReplacement.Suggest(b.Id, b.OfficeId, b.SeatCapacity, fleetAll, downSet));
        ViewData["DownDetail"] = openTickets.Where(t => downBusIds.Contains(t.BusId))
            .GroupBy(t => t.BusId)
            .ToDictionary(g => g.Key, g => string.Join(" · ", g.Select(t => t.Number + " " + t.FaultType)));
        return View();
    }

    /// <summary>
    /// الدفعة أ (أمر المالك ٢٨ ديسمبر): اقتصاديات الأسطول — تكلفة التعطل وفوات الإيراد، أيام توقف كل حافلة،
    /// قرار الإحلال بالأرقام، الإطارات كأصل، كفاءة الوقود لكل سائق، ومقارنة الورش بعرض عقد سنوي.
    /// قراءة فقط؛ لا تعدّل أي بيانات. عرض العقد السنوي يُدخله المالك ويُحفظ في الإعدادات.
    /// </summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> Economics(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var now = _clock.UtcNow;
        var from = now.AddMonths(-12);

        var buses = await _db.Buses.AsNoTracking()
            .Where(b => officeId == null || b.OfficeId == officeId)
            .Select(b => new Bus { Id = b.Id, Number = b.Number, OdometerKm = b.OdometerKm, OfficeId = b.OfficeId })
            .ToListAsync(ct);
        var busIds = buses.Select(b => b.Id).ToList();

        var tickets = await _db.MaintenanceTickets.AsNoTracking()
            .Where(t => busIds.Contains(t.BusId) && t.OpenedAtUtc >= from).ToListAsync(ct);
        var sales = await _db.Tickets.AsNoTracking()
            .Include(t => t.Trip)
            .Where(t => t.Status == TicketStatus.Issued && t.IssuedAtUtc >= from && t.Trip != null && t.Trip.BusId != null && busIds.Contains(t.Trip.BusId.Value))
            .ToListAsync(ct);
        var tires = await _db.Tires.AsNoTracking().Where(t => busIds.Contains(t.BusId)).ToListAsync(ct);
        var fuel = await _db.FuelLogs.AsNoTracking().Where(f => busIds.Contains(f.BusId) && f.Date >= from).ToListAsync(ct);
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.BusId != null && busIds.Contains(t.BusId!.Value) && t.DepartureAtUtc >= from).ToListAsync(ct);
        var drivers = await _db.Drivers.AsNoTracking().Select(d => new { d.Id, d.FullName }).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);

        var offers = new Dictionary<string, decimal>();
        foreach (var w in tickets.Where(t => !string.IsNullOrWhiteSpace(t.Workshop)).Select(t => t.Workshop!.Trim()).Distinct())
        {
            var raw = await _settings.GetAsync("fleet.workshopOffer." + w, "", ct);
            if (decimal.TryParse(raw, out var v) && v > 0) offers[w] = v;
        }

        var expenseRows = await _db.Expenses.AsNoTracking()
            .Where(e => e.OccurredAtUtc >= from && e.Workshop != null && e.Workshop != "").ToListAsync(ct);
        var report = FleetEconomicsService.Build(buses, tickets, sales, tires, fuel, trips, expenseRows, drivers, offers, now);
        ViewData["From"] = Fmt.ToCairo(from).ToString("dd/MM/yyyy");
        ViewData["To"] = Fmt.ToCairo(now).ToString("dd/MM/yyyy");
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        return View(report);
    }

    /// <summary>حفظ عرض العقد السنوي لورشة (رقم واحد يدخله المالك) — يُستخدم في المقارنة فقط.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveWorkshopOffer(string workshop, decimal? annualOffer, CancellationToken ct)
    {
        var name = (workshop ?? "").Trim();
        if (name.Length == 0) { TempData["Error"] = "اسم الورشة مطلوب."; return RedirectToAction(nameof(Economics)); }
        if (annualOffer is decimal v && v < 0) { TempData["Error"] = "المبلغ لا يكون سالبًا."; return RedirectToAction(nameof(Economics)); }
        await _settings.SetAsync("fleet.workshopOffer." + name, annualOffer is decimal x && x > 0 ? x.ToString("0.##") : "", ct);
        TempData["Success"] = annualOffer is > 0 ? $"حُفظ عرض {name}: {Fmt.Money(annualOffer.Value)} سنويًا." : $"أُزيل عرض {name}.";
        return RedirectToAction(nameof(Economics));
    }

    /// <summary>تقرير الصيانة — محروس بصلاحية مسؤول الصيانة مثل بقية شاشات الصيانة (فحص ٢٩ ديسمبر: كان بلا حارس).</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> MaintenanceReport(string? from, string? to, string? month, CancellationToken ct)
    {
        var (f, t, names) = await LoadMaintReportAsync(from, to, month, ct);
        ViewData["From"] = f.ToString("yyyy-MM-dd");
        ViewData["To"] = t.ToString("yyyy-MM-dd");
        ViewData["Month"] = f.Year.ToString("0000") + "-" + f.Month.ToString("00");
        return View(BuildReport(f, t, names));
    }

    /// <summary>تصدير تقرير الصيانة CSV — نفس أرقام الشاشة.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    public async Task<IActionResult> MaintenanceReportCsv(string? from, string? to, string? month, CancellationToken ct)
    {
        var (f, t, names) = await LoadMaintReportAsync(from, to, month, ct);
        var rep = BuildReport(f, t, names);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("النوع,الاسم,عدد التذاكر,مفتوحة,قيد العمل,منجزة,تكلفة القطع,أجرة العمل,مستندات,الإجمالي,الكيلومترات,لكل ١٠٠ كم");
        foreach (var r in rep.ByBus) sb.AppendLine(Row("حافلة", r));
        foreach (var r in rep.ByWorkshop) sb.AppendLine(Row("ورشة", r));
        foreach (var r in rep.ByFaultType) sb.AppendLine(Row("نوع عطل", r));
        sb.AppendLine(Row("الإجمالي", new CodeBus.Core.Services.MaintenanceReportService.Row("الإجمالي", rep.Tickets, rep.Open, rep.InProgress, rep.Closed, rep.PartsCost, rep.LaborCost, rep.DocsCost, rep.Total) { Km = rep.Km, Per100 = rep.Per100 }));
        sb.AppendLine();
        sb.AppendLine("الشهر,عدد التذاكر,الإجمالي,تكلفة القطع,أجرة العمل");
        foreach (var m in rep.Monthly) sb.AppendLine(string.Join(",", m.Label, m.Tickets, m.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), m.PartsCost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), m.LaborCost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"maintenance-report-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");

        static string Row(string kind, CodeBus.Core.Services.MaintenanceReportService.Row r)
            => string.Join(",", kind, r.Name, r.Tickets, r.Open, r.InProgress, r.Closed,
                r.PartsCost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                r.LaborCost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                r.DocsCost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                r.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                r.Km,
                r.Per100?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "");
    }

    private async Task<(DateTime From, DateTime To, Dictionary<int, string> BusNames)> LoadMaintReportAsync(string? from, string? to, string? month, CancellationToken ct)
    {
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var f = DateTime.TryParse(from, out var pf) ? pf.Date : new DateTime(today.Year, today.Month, 1);
        var t = DateTime.TryParse(to, out var pt) ? pt.Date : today;
        // بند ١٤: اختيار شهر كامل يُغطّي الفترة كلها (من أول الشهر إلى آخره).
        if (DateTime.TryParseExact(month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pm))
        {
            f = new DateTime(pm.Year, pm.Month, 1);
            t = f.AddMonths(1).AddDays(-1);
        }
        if (t < f) (f, t) = (t, f);
        var names = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number }).ToDictionaryAsync(x => x.Id, x => x.Number, ct);
        return (f, t, names);
    }

    private CodeBus.Core.Services.MaintenanceReportService.Report BuildReport(DateTime f, DateTime t, Dictionary<int, string> names)
    {
        var fromUtc = Fmt.FromCairo(f);
        var toUtc = Fmt.FromCairo(t.AddDays(1));
        var tickets = _db.MaintenanceTickets.AsNoTracking()
            .Where(x => x.OpenedAtUtc >= fromUtc && x.OpenedAtUtc < toUtc)
            .ToList();

        // بند ١٢: الكيلومترات المقطوعة في الفترة من عدّاد التعبئات (أعلى قراءة ناقص أدنى قراءة لكل حافلة).
        var fuel = _db.FuelLogs.AsNoTracking()
            .Where(x => x.Date >= f && x.Date < t.AddDays(1) && x.OdometerKm != null && x.VoidedAtUtc == null)
            .Select(x => new { x.BusId, Km = x.OdometerKm!.Value })
            .ToList();
        var kmByBus = fuel.GroupBy(x => x.BusId)
            .Select(g => new { BusId = g.Key, Km = g.Max(x => x.Km) - g.Min(x => x.Km) })
            .Where(x => x.Km > 0)
            .ToDictionary(x => x.BusId, x => x.Km);

        // بند ١٤: آخر ١٢ شهرًا من كل التذاكر (لا من تذاكر الفترة وحدها).
        var all = _db.MaintenanceTickets.AsNoTracking().ToList();
        var thisMonth = new DateTime(Fmt.ToCairo(_clock.UtcNow).Year, Fmt.ToCairo(_clock.UtcNow).Month, 1);
        var monthly = CodeBus.Core.Services.MaintenanceReportService.Monthly(all, thisMonth, 12, Fmt.ToCairo);

        return CodeBus.Core.Services.MaintenanceReportService.Build(tickets, names, kmByBus, monthly);
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMaintenance(int id, MaintenanceRequest model, CancellationToken ct)
    {
        var result = await _fleet.SaveMaintenanceAsync(User.ToActor(Machine.Describe(HttpContext)), id, model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (id > 0 ? "تم تعديل سجل الصيانة." : "تم تسجيل الصيانة.")
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFuel(int id, FuelRequest model, CancellationToken ct)
    {
        var result = await _fleet.SaveFuelAsync(User.ToActor(Machine.Describe(HttpContext)), id, model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (id > 0 ? "تم تعديل سجل التعبئة." : "تم تسجيل التعبئة.")
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "fuel" });
    }

    // ── الإبطال بدل الحذف (قرار المالك ٢٧ ديسمبر): لا حذف لسجل صيانة ولا تعبئة ──
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VoidMaint(int id, string? reason, CancellationToken ct)
    {
        var result = await _fleet.SetMaintenanceVoidAsync(User.ToActor(Machine.Describe(HttpContext)), id, true, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "أُبطل سجل الصيانة — بقي محفوظًا في السجل ولا يُحتسب في المجاميع."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnvoidMaint(int id, CancellationToken ct)
    {
        var result = await _fleet.SetMaintenanceVoidAsync(User.ToActor(Machine.Describe(HttpContext)), id, false, null, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُرجع سجل الصيانة إلى السارية." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VoidFuel(int id, string? reason, CancellationToken ct)
    {
        var result = await _fleet.SetFuelVoidAsync(User.ToActor(Machine.Describe(HttpContext)), id, true, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "أُبطلت التعبئة — بقيت محفوظة في السجل ولا تُحتسب في المجاميع."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "fuel" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnvoidFuel(int id, CancellationToken ct)
    {
        var result = await _fleet.SetFuelVoidAsync(User.ToActor(Machine.Describe(HttpContext)), id, false, null, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُرجعت التعبئة إلى السارية." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "fuel" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveBus(int id, string number, int capacity, string busType,
        string? model, string? licenceExpiry, string? insuranceExpiry, int? officeId,
        int? odometerKm, int? kmLastMaintenance, string? plateNumber, string? costCenter, string? trackingProviderId, string? petroappBusId, string? trackingProvider, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (id > 0)
        {
            var updated = await _fleet.UpdateBusAsync(actor, id, number, capacity, busType, model, licenceExpiry, insuranceExpiry, odometerKm, kmLastMaintenance, plateNumber, costCenter, trackingProviderId, petroappBusId, trackingProvider, ct);
            TempData[updated.Succeeded ? "Success" : "Error"] = updated.Succeeded ? "تم تعديل الحافلة." : updated.Error;
        }
        else
        {
            var created = await _fleet.CreateBusAsync(actor, new CreateBusRequest
            {
                Number = number, SeatCapacity = capacity, BusType = busType, OfficeId = officeId,
                OdometerKm = odometerKm, KmLastMaintenance = kmLastMaintenance,
                PlateNumber = plateNumber, CostCenter = costCenter, TrackingProviderId = trackingProviderId,
                PetroappBusId = petroappBusId, Model = model,
                LicenceExpiry = licenceExpiry, InsuranceExpiry = insuranceExpiry,
                TrackingProvider = trackingProvider
            }, ct);
            TempData[created.Succeeded ? "Success" : "Error"] = created.Succeeded
                ? $"تمت إضافة الحافلة {created.Value!.Number}." : created.Error;
        }
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddBus(CreateBusRequest request, CancellationToken ct)
    {
        var result = await _fleet.CreateBusAsync(User.ToActor(Machine.Describe(HttpContext)), request, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تمت إضافة الحافلة {result.Value!.Number}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateBus(int id, string number, int capacity, string busType,
        string? model, string? licenceExpiry, string? insuranceExpiry,
        int? odometerKm, int? kmLastMaintenance, string? plateNumber, string? costCenter, string? trackingProviderId, string? petroappBusId, string? trackingProvider, CancellationToken ct)
    {
        var result = await _fleet.UpdateBusAsync(User.ToActor(Machine.Describe(HttpContext)), id, number, capacity, busType,
            model, licenceExpiry, insuranceExpiry, odometerKm, kmLastMaintenance,
            plateNumber, costCenter, trackingProviderId, petroappBusId, trackingProvider, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تعديل الحافلة." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBus(int id, bool active, CancellationToken ct)
    {
        var result = await _fleet.SetBusActiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (active ? "تم تنشيط الحافلة." : "تم إيقاف الحافلة.") : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateDriver(int id, string fullName, string phone, string? licenseNumber, string? licenceExpiry, CancellationToken ct)
    {
        var result = await _fleet.UpdateDriverAsync(User.ToActor(Machine.Describe(HttpContext)), id, fullName, phone, licenseNumber, licenceExpiry, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تعديل السائق." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleDriver(int id, bool active, CancellationToken ct)
    {
        var result = await _fleet.SetDriverActiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (active ? "تم تنشيط السائق." : "تم إيقاف السائق.") : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDriver(CreateDriverRequest model, CancellationToken ct)
    {
        var result = await _fleet.CreateDriverAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"تمت إضافة السائق {result.Value!.FullName}."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Documents(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        return View(new FleetDocumentsViewModel
        {
            Documents = await _fleet.ListDocumentsAsync(actor, null, ct),
            Buses = await _fleet.ListBusesAsync(actor, null, ct),
            Drivers = await _fleet.ListDriversAsync(actor, null, ct),
            CanManage = Permissions.Has(actor.Role, Capability.ManageFleet),
            CanManageMaint = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance),
            Renewals = await _fleet.ListRenewalRequestsAsync(actor, ct),
            Policies = await _fleet.ListInsurancePoliciesAsync(actor, ct),
            DueInstallments = (await _fleet.ListInsurancePoliciesAsync(actor, ct))
                .SelectMany(p => p.Installments.Where(i => i.PaidAtUtc is null).Select(i => (i, p)))
                .OrderBy(x => x.i.DueDate).Take(30).ToList(),
            LicenceExpenses = await _db.Expenses.AsNoTracking()
                .Where(e => e.Category == "تراخيص" && e.ReversedAtUtc == null)
                .OrderByDescending(e => e.OccurredAtUtc).Take(50).ToListAsync(ct),
            Accidents = await new AccidentService(_db, _clock, new AuditService(_db, _clock)).ListAsync(actor, null, ct),
            LicenceBudget = await new LicenceBudgetService(_db, _settings).GetAsync(actor, Fmt.ToCairo(_clock.UtcNow).Year, ct),
            LicenceSettings = await new LicenceSettingsService(_db, _settings, _clock).GetAsync(ct),
            LicenceExpiring = await new LicenceSettingsService(_db, _settings, _clock).ExpiringAsync(actor, ct)
        });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDocument(int id, FleetDocumentRequest model, CancellationToken ct)
    {
        var result = await _fleet.SaveDocumentAsync(User.ToActor(Machine.Describe(HttpContext)), id, model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (id > 0 ? "تم تعديل المستند." : "تم تسجيل المستند.")
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteDocument(int id, CancellationToken ct)
    {
        var result = await _fleet.DeleteDocumentAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حذف المستند." : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    /// <summary>تنبيهات أعلى صفحة الأسطول كما في القديمة (mtAlertCard): صيانة كل نوع لكل حافلة، رخص وتأمينات، مستندات، ومخزون.</summary>
    private async Task<IReadOnlyList<FleetAlertRow>> BuildAlertsAsync(FleetViewModel view, CancellationToken ct)
    {
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;
        var docAlertDays = view.DocAlertDays > 0 ? view.DocAlertDays : 30;
        var rows = new List<FleetAlertRow>();

        var mtTypes = view.MaintTypes.Select(t => (Name: t.Name, Key: t.Name, Days: t.Days)).ToArray();

        string BusName(int id) => view.Buses.FirstOrDefault(b => b.Id == id) is { } b
            ? (string.IsNullOrWhiteSpace(b.Number) ? "حافلة #" + b.Id : b.Number) : "—";

        foreach (var bus in view.Buses)
        {
            foreach (var ty in mtTypes)
            {
                var last = view.Maintenance
                    .Where(m => m.BusId == bus.Id && (m.Type ?? "").Contains(ty.Key))
                    .Select(m => (DateTime?)Fmt.ToCairo(m.Date).Date)
                    .OrderByDescending(d => d)
                    .FirstOrDefault();
                if (last is null)
                {
                    // «لم تُسجَّل صيانة بعد» ليست تنبيهًا عاجلًا: خمسة أسطر لكل حافلة تغرق الجدول وتخفي المتأخر الحقيقي.
                    // تبقى ظاهرة في صفحة الحافلة وفي عمود الصيانة بجدول الأسطول.
                    continue;
                }
                var elapsed = (today - last.Value).Days;
                var left = ty.Days - elapsed;
                if (left > 7) continue;
                var due = last.Value.AddDays(ty.Days);
                rows.Add(new FleetAlertRow("صيانة", BusName(bus.Id), ty.Name,
                    left < 0 ? $"متأخرة {-left} يوم" : $"باقٍ {left} يوم",
                    due.ToString("yyyy-MM-dd"), left < 0));
            }
            var kmLimit = view.KmAlert > 0 ? view.KmAlert : 5000;
            var kmState = MaintenanceKm.Evaluate(bus.OdometerKm, bus.KmLastMaintenance, kmLimit);
            if (kmState.State == MaintenanceKm.State.Overdue)
                rows.Add(new FleetAlertRow("كيلومترات", BusName(bus.Id), "عداد الكيلومترات",
                    $"مشى {Fmt.Int(kmState.SinceKm)} كم منذ آخر صيانة (الحد {Fmt.Int(kmLimit)}) — الصيانة مستحقة", "—", true));
            else if (kmState.State == MaintenanceKm.State.DueSoon)
                rows.Add(new FleetAlertRow("كيلومترات", BusName(bus.Id), "صيانة قادمة",
                    $"باقٍ {Fmt.Int(kmState.LeftKm)} كم لموعد الصيانة (الحد {Fmt.Int(kmLimit)})", "—", false));

            if (bus.LicenceExpiry is { } lic) AddDoc(rows, BusName(bus.Id), "رخصة الحافلة", lic);
            if (bus.InsuranceExpiry is { } ins) AddDoc(rows, BusName(bus.Id), "تأمين الحافلة", ins);
        }

        foreach (var d in view.Drivers.Where(d => d.LicenceExpiry != null))
            AddDoc(rows, "", "رخصة السائق " + d.FullName, d.LicenceExpiry!.Value);

        foreach (var doc in await _db.FleetDocuments.AsNoTracking().Where(d => d.ExpiresAt != null).ToListAsync(ct))
        {
            var owner = doc.OwnerType == "bus"
                ? BusName(doc.OwnerId)
                : view.Drivers.FirstOrDefault(x => x.Id == doc.OwnerId)?.FullName ?? "";
            AddDoc(rows, owner, doc.Kind, doc.ExpiresAt!.Value);
        }

        foreach (var part in await _db.Parts.AsNoTracking().Where(p => p.IsActive && p.MinQuantity > 0 && p.Quantity <= p.MinQuantity).ToListAsync(ct))
            rows.Add(new FleetAlertRow("مخزون", "", "مخزون " + part.Name,
                $"المتبقي {Fmt.Int(part.Quantity)} والحد الأدنى {Fmt.Int(part.MinQuantity)}", "—", true));

        return rows.OrderBy(r => r.Late ? 0 : 1).ToList();

        void AddDoc(List<FleetAlertRow> list, string owner, string kind, DateTime expires)
        {
            var when = Fmt.ToCairo(expires).Date;
            var left = (when - today).Days;
            if (left > docAlertDays) return;
            list.Add(new FleetAlertRow("مستند", owner, kind,
                left < 0 ? $"منتهٍ منذ {-left} يوم" : $"ينتهي بعد {left} يوم",
                when.ToString("yyyy-MM-dd"), left < 0));
        }
    }

    private static int ParseInt(Dictionary<string, string> all, string key, int fallback)
        => all.TryGetValue(key, out var raw) && int.TryParse(raw, out var v) ? v : fallback;

    /// <summary>أنواع الصيانة المحفوظة (القديمة: settings.mtypes) وإلا الافتراضية الخمسة.</summary>
    private async Task<IReadOnlyList<MaintTypeRow>> MaintTypesAsync(CancellationToken ct)
    {
        var raw = await _settings.GetAsync(SettingsService.FleetMaintTypes, string.Empty, ct);
        // التحليل في Core ومحمي من قيمة k الفارغة (كان يرمي استثناءً فيسقط كل النوع إلى القائمة الافتراضية).
        var list = CodeBus.Core.Services.MaintTypesJson.Parse(raw)
            .Select(r => new MaintTypeRow(r.Name, r.Days, r.Km)).ToList();
        if (list.Count == 0)
            list = BusMaintenance.DefaultTypes.Select(t => new MaintTypeRow(t.Name, t.Days)).ToList();
        // أمر المالك ٢٨ ديسمبر: القائمة الثابتة تسعة بنود — يُكمَّل الناقص بمده الافتراضية ولا يُحذف نوع أضافه المالك.
        foreach (var d in BusMaintenance.DefaultTypes)
            if (!list.Any(r => r.Name == d.Name)) list.Add(new MaintTypeRow(d.Name, d.Days));
        return list;
    }

    // ===== قائمة فحص الحافلة (أمر المالك ٢٨ ديسمبر): تسعة بنود ثابتة، لكل بند «تم» و«تعديل» و«حذف» =====

    /// <summary>«تم»: يسجّل تاريخ الفحص والوقت تلقائيًّا بلا إدخال، ويحسب القادم على مدة النوع.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MaintMarkDone(int busId, string type, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) { TempData["Error"] = "الحافلة غير موجودة."; return RedirectToAction(nameof(Maintenance)); }
        type = (type ?? string.Empty).Trim();
        var known = (await MaintTypesAsync(ct)).FirstOrDefault(t => t.Name == type);
        if (known is null) { TempData["Error"] = "نوع الصيانة غير معروف — الأنواع ثابتة من جدول الأنواع."; return RedirectToAction(nameof(Maintenance), new { bus = busId }); }

        var now = _clock.UtcNow;
        var log = new BusMaintenance
        {
            BusId = busId, OfficeId = bus.OfficeId, Date = now,
            Type = known.Name, Cost = 0m, NextDate = now.AddDays(known.Days),
            Note = "تم من قائمة الفحص", CreatedAtUtc = now, UserId = actor.UserId
        };
        _db.BusMaintenances.Add(log);
        await _db.SaveChangesAsync(ct);
        new AuditService(_db, _clock).Log(actor, "تسجيل صيانة (تم)", "BusMaintenance", log.Id.ToString(),
            $"حافلة {bus.Number} · {known.Name} · بتاريخ {Fmt.DateTime12(now)} · القادم {Fmt.Date(log.NextDate!.Value)}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = $"سُجّل «{known.Name}» لحافلة {bus.Number} بتاريخ {Fmt.DateTime12(now)} — القادم {Fmt.Date(log.NextDate!.Value)}.";
        return RedirectToAction(nameof(Maintenance), new { bus = busId });
    }

    /// <summary>«تعديل»: تاريخ أو ملاحظة أو تكلفة السجل.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MaintUpdate(int id, string? date, decimal? cost, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var log = await _db.BusMaintenances.FirstOrDefaultAsync(m => m.Id == id && m.VoidedAtUtc == null, ct);
        if (log is null) { TempData["Error"] = "السجل غير موجود أو محذوف."; return RedirectToAction(nameof(Maintenance)); }
        if (DateTime.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
        {
            log.Date = Fmt.FromCairo(d);
            var days = (await MaintTypesAsync(ct)).FirstOrDefault(t => t.Name == log.Type)?.Days ?? 30;
            log.NextDate = log.Date.AddDays(days);
        }
        if (cost is decimal c && c >= 0m) log.Cost = c;
        if (note is not null) log.Note = note.Trim();
        new AuditService(_db, _clock).Log(actor, "تعديل سجل صيانة", "BusMaintenance", log.Id.ToString(),
            $"{log.Type} · {Fmt.Date(log.Date)} · تكلفة {Fmt.Money(log.Cost)}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "حُفظ تعديل السجل.";
        return RedirectToAction(nameof(Maintenance), new { bus = log.BusId });
    }

    /// <summary>«حذف»: إبطال موسوم — السجل يبقى ويُستبعد، ويُسجَّل من حذف ومتى ولماذا.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MaintVoid(int id, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var log = await _db.BusMaintenances.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (log is null) { TempData["Error"] = "السجل غير موجود."; return RedirectToAction(nameof(Maintenance)); }
        if (log.VoidedAtUtc is not null) { TempData["Error"] = "السجل محذوف أصلًا."; return RedirectToAction(nameof(Maintenance), new { bus = log.BusId }); }
        log.VoidedAtUtc = _clock.UtcNow;
        log.VoidedByUserId = actor.UserId;
        log.VoidReason = string.IsNullOrWhiteSpace(reason) ? "حذف من قائمة الفحص" : reason.Trim();
        new AuditService(_db, _clock).Log(actor, "إبطال سجل صيانة (حذف موسوم)", "BusMaintenance", log.Id.ToString(),
            $"{log.Type} · {Fmt.Date(log.Date)} · السبب: {log.VoidReason}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "أُبطل السجل وبقي في الأرشيف مع اسم من حذفه ووقته.";
        return RedirectToAction(nameof(Maintenance), new { bus = log.BusId });
    }

    /// <summary>أنواع الأعطال (البند ١٦): من الإعدادات، وإلا القائمة الافتراضية.</summary>
    private async Task<IReadOnlyList<string>> FaultTypesAsync(CancellationToken ct)
    {
        var raw = await _settings.GetAsync(SettingsService.FleetFaultTypes, string.Empty, ct);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                var list = doc.RootElement.EnumerateArray().Select(e => (e.GetString() ?? "").Trim())
                    .Where(s => s.Length > 0).Distinct().ToList();
                if (list.Count > 0) return list;
            }
            catch { }
        }
        return CodeBus.Core.Domain.MaintenanceTicket.FaultTypes.ToList();
    }

    private async Task SaveFaultTypesAsync(IEnumerable<string> names, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct());
        await _settings.SetAsync(SettingsService.FleetFaultTypes, json, ct);
    }

    /// <summary>الفنيون وأرقامهم (البند ١٦).</summary>
    private async Task<IReadOnlyList<TechnicianRow>> TechniciansAsync(CancellationToken ct)
    {
        var raw = await _settings.GetAsync(SettingsService.FleetTechnicians, string.Empty, ct);
        var list = new List<TechnicianRow>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var n = el.TryGetProperty("n", out var np) ? (np.GetString() ?? "").Trim() : "";
                var p = el.TryGetProperty("p", out var pp) ? (pp.GetString() ?? "").Trim() : "";
                if (n.Length > 0) list.Add(new TechnicianRow(n, p));
            }
        }
        catch { list.Clear(); }
        return list;
    }

    private async Task SaveTechniciansAsync(IEnumerable<TechnicianRow> rows, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(rows.Select(r => new { n = r.Name, p = r.Phone }));
        await _settings.SetAsync(SettingsService.FleetTechnicians, json, ct);
    }

    private async Task SaveMaintTypesAsync(IEnumerable<MaintTypeRow> rows, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(rows.Select(r => new { n = r.Name, d = r.Days, k = r.Km }));
        await _settings.SetAsync(SettingsService.FleetMaintTypes, json, ct);
    }

    /// <summary>حفظ إعدادات الصيانة والتنبيهات (القديمة: mtSetSave).</summary>
    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFleetSettings(int kmAlert, int kmPerLitre, int docAlertDays, CancellationToken ct)
    {
        await _settings.SetAsync(SettingsService.FleetKmAlert, Math.Max(0, kmAlert).ToString(), ct);
        await _settings.SetAsync(SettingsService.FleetKmPerLitre, Math.Max(0, kmPerLitre).ToString(), ct);
        await _settings.SetAsync(SettingsService.FleetDocAlertDays, (docAlertDays <= 0 ? 30 : docAlertDays).ToString(), ct);
        TempData["Success"] = "حُفظت إعدادات الصيانة والتنبيهات.";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>إضافة أو تعديل نوع صيانة ومدة تكراره (القديمة: mtTypeForm).</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMaintType(string name, int days, int? km, int index, CancellationToken ct)
    {
        // توليد بند جديد أو تعديل أنواع الصيانة: المالك والمدير فقط، ويُرفض في السيرفر لا في الشاشة وحدها.
        var who = User.ToActor(Machine.Describe(HttpContext));
        if (who.Role is not (Role.Owner or Role.Manager or Role.Trainer))
        {
            TempData["Error"] = "توليد بند أو تعديل أنواع الصيانة للمالك والمدير فقط.";
            return RedirectToAction(nameof(Maintenance));
        }
        name = (name ?? string.Empty).Trim();
        if (name.Length < 2)
        {
            TempData["Error"] = "اسم نوع الصيانة مطلوب.";
            return RedirectToAction(nameof(Index), new { tab = "maint" });
        }
        var list = (await MaintTypesAsync(ct)).ToList();
        var row = new MaintTypeRow(name, days <= 0 ? 30 : days, km is > 0 ? km : null);
        if (index >= 0 && index < list.Count) list[index] = row;
        else if (!list.Any(r => r.Name == name)) list.Add(row);
        await SaveMaintTypesAsync(list, ct);
        TempData["Success"] = "حُفظ نوع الصيانة.";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>حذف نوع صيانة (القديمة: mtTypeDel).</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMaintType(int index, CancellationToken ct)
    {
        var list = (await MaintTypesAsync(ct)).ToList();
        if (index >= 0 && index < list.Count) list.RemoveAt(index);
        await SaveMaintTypesAsync(list, ct);
        TempData["Success"] = "حُذف النوع.";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>
    /// حالة الربط بشركة التتبع (تراب): لكل أتوبيس لوحته ومركز تكلفته ورقم الأتوبيس عند التتبع وحالته،
    /// وعدد الناقص. عرض فقط — لا سحب بيانات ولا تكامل قبل وصول وثيقة الربط وبيانات الدخول.
    /// </summary>
    [RequireCapability(Capability.ViewTrips)]
    /// <summary>نص حالة الربط الموحّد لكل صفحات التتبع — مصدر واحد للحقيقة.</summary>
    internal static string TrackingStatusText(CodeBus.Core.Services.ETrackConfig cfg, int devices)
    {
        var last = cfg.LastSyncUtc is null ? "لم تُجرَ مزامنة بعد" : "آخر مزامنة: " + CodeBus.Core.Services.Fmt.DateTime12(cfg.LastSyncUtc.Value);
        if (!cfg.Enabled || !cfg.HasPassword)
            return "غير مربوط — الربط متوقف حتى تُكتب كلمة مرور eTrack.";
        if (!string.IsNullOrWhiteSpace(cfg.LastError) && (cfg.LastSyncUtc is null || cfg.LastSyncUtc.Value < DateTime.UtcNow.AddMinutes(-90)))
            return $"مربوط ولا يستجيب — آخر خطأ: {cfg.LastError} · {last}";
        return $"مربوط ويعمل — {last} · أجهزة مستجيبة: {devices}";
    }

    public async Task<IActionResult> Tracking(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var buses = (await _fleet.ListBusesAsync(actor, officeId, ct)).OrderBy(b => b.Number).ToList();
        var offices = (await _offices.ListAsync(true, ct)).ToDictionary(o => o.Id, o => o.Name);
        ViewData["OfficeNames"] = offices;
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageFleet);
        ViewData["CanManageMaint"] = PermissionService.Can(actor.Role, User.ToPermOverrides(), Capability.ManageMaintenance);
        // شاشة التتبع GPS وحدها (فصلها المالك عن بتروآب ٢٦ ديسمبر): المزوّد وحالة الربط.
        // فكرة المالك ٥: توقفات اليوم لكل جهاز من عيّنات الموقع المحفوظة (سكون ≥ ٥ دقائق داخل ١٥٠ مترًا).
        var dayStartUtc = Fmt.FromCairo(Fmt.ToCairo(_clock.UtcNow).Date);
        var deviceIds = await _db.TrackingDevices.AsNoTracking().Where(d => d.IsActive).Select(d => d.Id).ToListAsync(ct);
        var samples = await _db.TrackingPositions.AsNoTracking()
            .Where(p => deviceIds.Contains(p.DeviceId) && p.AtUtc >= dayStartUtc)
            .Select(p => new { p.DeviceId, p.AtUtc, p.Lat, p.Lon, p.SpeedKmh })
            .ToListAsync(ct);
        var deviceLabels = await _db.TrackingDevices.AsNoTracking().Where(d => d.IsActive)
            .Select(d => new { d.Id, d.Label }).ToDictionaryAsync(x => x.Id, x => x.Label, ct);
        ViewData["Stops"] = samples.GroupBy(x => x.DeviceId)
            .Select(g => new
            {
                Label = deviceLabels.TryGetValue(g.Key, out var lb) ? lb : "جهاز #" + g.Key,
                Count = TrackingStopService.ComputeStops(g.Select(x => (x.AtUtc, x.Lat, x.Lon, x.SpeedKmh))).Count,
                Stops = TrackingStopService.ComputeStops(g.Select(x => (x.AtUtc, x.Lat, x.Lon, x.SpeedKmh))).Take(8).ToList(),
                Samples = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .ToList();
        var provider = await _settings.GetAsync("tracking.provider", "eTrack", ct);
        ViewData["Provider"] = string.IsNullOrWhiteSpace(provider) ? "eTrack" : provider;
        ViewData["ProviderFromSettings"] = !string.IsNullOrWhiteSpace(provider);
        ViewData["HasKey"] = !string.IsNullOrWhiteSpace(await _settings.GetAsync("tracking.apiKey", "", ct));
        // طلب المالك ٢٧ ديسمبر: الرابط والمفتاح يُدخلان مرة واحدة هنا، ويُعرضان مقنَّعين.
        var apiUrl = await _settings.GetAsync("tracking.apiUrl", "", ct);
        ViewData["ApiUrlMasked"] = Mask(apiUrl);
        ViewData["HasUrl"] = !string.IsNullOrWhiteSpace(apiUrl);
        // نفس محرّك /ETrack: الأجهزة المربوطة تُعرض هنا بحالتها وآخر قراءة.
        var devices = await _etrack.DevicesAsync(ct);
        ViewData["DevicesByBus"] = devices
            .Where(d => !string.IsNullOrWhiteSpace(d.BusNumber))
            .GroupBy(d => d.BusNumber!.Trim())
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.IsActive).First());
        // نص حالة واحد صادق (عيب ١ يناير: صفحة الأسطول كانت تقول «بانتظار مفتاح القراءة» و/ETrack يعمل).
        var ecfg = await _etrackSettings.GetAsync(ct);
        ViewData["EtrackEnabled"] = ecfg.Enabled;
        ViewData["LinkStatus"] = TrackingStatusText(ecfg, devices.Count);
        ViewData["LinkStatusOk"] = ecfg.Enabled && ecfg.HasPassword;
        return View(buses);
    }

    /// <summary>ربط جهاز تتبّع بحافلة من شاشة الأسطول — بنفس محرّك /ETrack (المالك وحده).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkTracking(int busId, string imei, string? portalDeviceId, double? startOdometerKm, CancellationToken ct)
    {
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) { TempData["Error"] = "الحافلة غير موجودة."; return RedirectToAction(nameof(Tracking)); }
        var plate = string.IsNullOrWhiteSpace(bus.PlateNumber) ? bus.Number : bus.PlateNumber;
        var r = await _etrack.LinkAsync(User.ToActor(Machine.Describe(HttpContext)), imei, bus.Number, plate, portalDeviceId, startOdometerKm, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"رُبط جهاز «{bus.Number}» — القراءة تعمل من نفس محرّك شاشة التتبّع."
            : r.Error;
        return RedirectToAction(nameof(Tracking));
    }

    /// <summary>مزامنة فورية من شاشة الأسطول.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncTracking(CancellationToken ct)
    {
        var r = await _etrack.SyncAsync(ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"تمّت المزامنة — تحدّث {r.Value} جهازًا."
            : r.Error;
        return RedirectToAction(nameof(Tracking));
    }

    /// <summary>يقنّع قيمة إعداد طويلة: يبقي طرفيها ويكتم وسطها — لا تُعرض قيمة المفتاح أبدًا.</summary>
    private static string Mask(string? value)
    {
        var v = (value ?? string.Empty).Trim();
        if (v.Length == 0) return string.Empty;
        if (v.Length <= 8) return new string('•', v.Length);
        return v[..6] + new string('•', Math.Min(18, v.Length - 10)) + v[^4..];
    }

    /// <summary>حفظ رابط القراءة ومفتاح القراءة لمزوّد التتبع (طلب المالك ٢٧ ديسمبر) — المالك أو المدير فقط.</summary>
    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTracking(string? provider, string? apiUrl, string? apiKey, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (!string.IsNullOrWhiteSpace(provider))
            await _settings.SetAsync("tracking.provider", provider.Trim(), ct);
        if (apiUrl is not null)
            await _settings.SetAsync("tracking.apiUrl", apiUrl.Trim(), ct);
        // المفتاح لا يُكتب فوقه بفراغ: الحقل الفارغ يعني «اتركه كما هو».
        var keyChanged = !string.IsNullOrWhiteSpace(apiKey);
        if (keyChanged)
            await _settings.SetAsync("tracking.apiKey", apiKey!.Trim(), ct);
        var audit = new AuditService(_db, _clock);
        audit.Log(actor, "ضبط ربط التتبع GPS", "Settings", "tracking",
            $"المزوّد {provider?.Trim() ?? "—"} · الرابط {(string.IsNullOrWhiteSpace(apiUrl) ? "—" : "مُدخل")} · المفتاح {(keyChanged ? "تغيّر" : "كما هو")}");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = keyChanged
            ? "حُفظ رابط القراءة ومفتاح القراءة — الربط جاهز للاستخدام."
            : "حُفظ رابط القراءة. المفتاح بقي كما هو (لا يُعرض ولا يُكتب فوقه بفراغ).";
        return RedirectToAction(nameof(Tracking));
    }

    // ===== تذاكر الصيانة (البند ١٣): مستند لكل مركبة بلا قيد محاسبي =====

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenTicket(int busId, string? faultType, string? description,
        string? workshop, string? technicianName, string? technicianAt, int? odometerKm, decimal? laborCost, string? note, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.CreateAsync(User.ToActor(Machine.Describe(HttpContext)), new MaintenanceTicketService.TicketInput
        {
            BusId = busId,
            FaultType = faultType,
            Description = description,
            Workshop = workshop,
            TechnicianName = technicianName,
            TechnicianAt = technicianAt,
            OdometerKm = odometerKm,
            LaborCost = laborCost,
            Note = note
        }, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"فُتحت تذكرة صيانة {result.Value!.Number} للحافلة."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TicketPart(int ticketId, int partId, int quantity, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.AddPartAsync(User.ToActor(Machine.Describe(HttpContext)), ticketId, partId, quantity, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "صُرفت القطعة على التذكرة وخُصمت من المخزون." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TicketReturn(int lineId, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.ReturnPartAsync(User.ToActor(Machine.Describe(HttpContext)), lineId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُعيدت القطعة إلى المخزون." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>بدء العمل على تذكرة صيانة: من «مفتوحة» إلى «قيد العمل».</summary>
    /// <summary>تصدير تذاكر الصيانة CSV: التذاكر نفسها + ملخص لكل حافلة + ملخص لكل نوع عطل.</summary>
    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> ExportMaint(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var list = await tickets.ListAsync(actor, null, null, ct);
        var byBus = await tickets.SummaryAsync(actor, ct);
        var byFault = await tickets.FaultSummaryAsync(actor, ct);
        var buses = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number }).ToListAsync(ct);

        string Esc(string? t) => "\"" + (t ?? string.Empty).Replace("\"", "\"\"") + "\"";
        string M(decimal v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("التذكرة,الحافلة,العطل,الفني,وقت الفني,القطع,أجرة,قطع,فواتير,الإجمالي,الحالة,فُتحت,أُنجزت");
        foreach (var t in list)
            sb.AppendLine(string.Join(",", new[]
            {
                Esc(t.Number),
                Esc(buses.FirstOrDefault(b => b.Id == t.BusId)?.Number ?? ("#" + t.BusId)),
                Esc(string.IsNullOrWhiteSpace(t.Description) ? t.FaultType : t.FaultType + " — " + t.Description),
                Esc(t.TechnicianName),
                Esc(t.TechnicianAtUtc is null ? "" : Fmt.DateTime12(t.TechnicianAtUtc.Value)),
                Esc(string.Join(" · ", t.Parts.Select(p => $"{p.PartName}×{p.Quantity}"))),
                M(t.LaborCost), M(t.PartsCost), M(t.DocsCost), M(t.TotalCost),
                Esc(CodeBus.Core.Domain.MaintenanceStatusNames.Of(t.Status)),
                Esc(Fmt.DateTime12(t.OpenedAtUtc)),
                Esc(t.ClosedAtUtc is null ? "" : Fmt.DateTime12(t.ClosedAtUtc.Value))
            }));
        sb.AppendLine();
        sb.AppendLine("لكل حافلة,عدد التذاكر,مفتوحة,قيد العمل,منجزة,أجور,قطع,متوسط أيام الإغلاق");
        foreach (var r in byBus)
            sb.AppendLine(string.Join(",", new[] { Esc(buses.FirstOrDefault(b => b.Id == r.BusId)?.Number ?? ("#" + r.BusId)), r.Tickets.ToString(), r.Open.ToString(), r.InProgress.ToString(), r.Closed.ToString(), M(r.Labor), M(r.Parts), r.AvgCloseDays.ToString("0.0") }));
        sb.AppendLine();
        sb.AppendLine("لكل نوع عطل,عدد التذاكر,مفتوحة,قيد العمل,منجزة,أجور,قطع,الإجمالي,متوسط أيام الإغلاق");
        foreach (var f in byFault)
            sb.AppendLine(string.Join(",", new[] { Esc(f.FaultType), f.Tickets.ToString(), f.Open.ToString(), f.InProgress.ToString(), f.Closed.ToString(), M(f.Labor), M(f.Parts), M(f.Total), f.AvgCloseDays.ToString("0.0") }));

        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv; charset=utf-8", $"maintenance-{Fmt.ToCairo(_clock.UtcNow):yyyyMMdd}.csv");
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TicketStart(int ticketId, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.StartAsync(User.ToActor(Machine.Describe(HttpContext)), ticketId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "التذكرة صارت «قيد العمل»." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TicketClose(int ticketId, string? note, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.CloseAsync(User.ToActor(Machine.Describe(HttpContext)), ticketId, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُغلقت التذكرة." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    /// <summary>البند ١٤: فاتورة صيانة أو مصروف آخر مرتبط بتذكرة — يُرحَّل ويُضاف لتكلفة التذكرة.</summary>
    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TicketDoc(int ticketId, int busId, string? kind, string? docDate, decimal amount,
        string? accountCode, bool paidNow, int? supplierId, string? supplierName, string? note, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.AddCostDocAsync(User.ToActor(Machine.Describe(HttpContext)), ticketId > 0 ? ticketId : null,
            busId, kind, docDate, amount, accountCode, paidNow, supplierId, supplierName, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل المستند {result.Value!.Number} بمبلغ {Fmt.Money(result.Value.Amount)} ورُحّل قيده، وأُضيف لتكلفة التذكرة."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    // ===== البند ١٦: أنواع الأعطال والفنيون =====

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFaultType(string? name, CancellationToken ct)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length == 0)
        {
            TempData["Error"] = "اكتب اسم نوع العطل.";
            return RedirectToAction(nameof(Index), new { tab = "maint" });
        }
        var list = (await FaultTypesAsync(ct)).ToList();
        if (!list.Contains(clean)) list.Add(clean);
        await SaveFaultTypesAsync(list, ct);
        TempData["Success"] = $"أُضيف نوع العطل «{clean}».";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteFaultType(string? name, CancellationToken ct)
    {
        var clean = (name ?? string.Empty).Trim();
        var list = (await FaultTypesAsync(ct)).Where(n => n != clean).ToList();
        if (list.Count == 0) list.Add("عام");
        await SaveFaultTypesAsync(list, ct);
        TempData["Success"] = $"حُذف نوع العطل «{clean}».";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageMaintenance)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTechnician(string? name, string? phone, CancellationToken ct)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length == 0)
        {
            TempData["Error"] = "اكتب اسم الفني.";
            return RedirectToAction(nameof(Index), new { tab = "maint" });
        }
        var list = (await TechniciansAsync(ct)).Where(t => t.Name != clean).ToList();
        list.Add(new TechnicianRow(clean, (phone ?? string.Empty).Trim()));
        await SaveTechniciansAsync(list, ct);
        TempData["Success"] = $"حُفظ الفني «{clean}».";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteTechnician(string? name, CancellationToken ct)
    {
        var clean = (name ?? string.Empty).Trim();
        var list = (await TechniciansAsync(ct)).Where(t => t.Name != clean).ToList();
        await SaveTechniciansAsync(list, ct);
        TempData["Success"] = $"حُذف الفني «{clean}».";
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    // ===== البند ١٥: تذاكر الصيانة الدورية (موافقة + قيد تلقائي بمركز تكلفة المركبة) =====

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenScheduledTicket(int busId, string? maintType, decimal? laborCost, bool paidNow, string? note, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.CreateScheduledAsync(User.ToActor(Machine.Describe(HttpContext)), busId, maintType, laborCost, paidNow, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"فُتحت تذكرة صيانة دورية {result.Value!.Number} ({result.Value.MaintType}) — بانتظار الاعتماد."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveTicket(int ticketId, bool paidNow, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.ApproveAsync(User.ToActor(Machine.Describe(HttpContext)), ticketId, paidNow, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "اعتُمدت التذكرة ورُحّل قيدها بمركز تكلفة المركبة."
            : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectTicket(int ticketId, string? reason, CancellationToken ct)
    {
        var tickets = new MaintenanceTicketService(_db, _clock, new AuditService(_db, _clock));
        var result = await tickets.RejectAsync(User.ToActor(Machine.Describe(HttpContext)), ticketId, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "رُفضت التذكرة." : result.Error;
        return RedirectToAction(nameof(Index), new { tab = "maint" });
    }

    // ===== البند ٢٢: طلبات تجديد الرخص والتأمين =====

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestRenewal(int busId, int? documentId, string? kind, string? currentExpiry, string? note, CancellationToken ct)
    {
        DateTime? expiry = DateTime.TryParseExact((currentExpiry ?? string.Empty).Trim(), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
        var result = await _fleet.CreateRenewalRequestAsync(User.ToActor(Machine.Describe(HttpContext)), busId, documentId, kind, expiry, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"فُتح طلب تجديد {result.Value!.Kind}."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteRenewal(int id, string? newExpiry, string? note, CancellationToken ct)
    {
        DateTime? expiry = DateTime.TryParseExact((newExpiry ?? string.Empty).Trim(), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
        var result = await _fleet.CompleteRenewalRequestAsync(User.ToActor(Machine.Describe(HttpContext)), id, expiry, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُنجز التجديد." : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelRenewal(int id, string? note, CancellationToken ct)
    {
        var result = await _fleet.CancelRenewalRequestAsync(User.ToActor(Machine.Describe(HttpContext)), id, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُلغي الطلب." : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    /// <summary>البند ٢٠: تسجيل مصروف ترخيص/تأمين لحافلة — يُسجَّل كمصروف «تراخيص» ويُقيَّد في خزينة مكتبها.</summary>
    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLicenceExpense(int busId, decimal amount, string? kind, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) { TempData["Error"] = "الحافلة غير موجودة."; return RedirectToAction(nameof(Documents)); }
        var label = string.IsNullOrWhiteSpace(kind) ? "ترخيص" : kind!.Trim();
        var expenses = new CodeBus.Core.Services.ExpenseService(_db, _clock, new AuditService(_db, _clock));
        var result = await expenses.AddAsync(actor, bus.OfficeId, "تراخيص", amount,
            $"{label} — حافلة {bus.Number}" + (string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}"), bus.Id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل مصروف {label} للحافلة {bus.Number} بمبلغ {Fmt.Money(amount)} ورُحّل على خزينة مكتبها."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    // ===== البند ٢٥: إعدادات التراخيص وأنواعها ومدد التنبيه =====

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLicenceSettings(string? types, int alertDays, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new LicenceSettingsService(_db, _settings, _clock).SetAsync(actor, types, alertDays, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُفظت إعدادات التراخيص: {result.Value!.Types.Count} نوعًا ومدة تنبيه {result.Value.AlertDays} يومًا."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    // ===== البند ٢٤: موازنة التراخيص مقابل الفعلي =====

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLicenceBudget(int year, decimal amount, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new LicenceBudgetService(_db, _settings).SetAsync(actor, year, amount, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"حُفظت موازنة تراخيص سنة {year}: {Fmt.Money(amount)} ج.م."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    // ===== البند ٢٣: الحوادث والتعويضات =====

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAccident(AccidentService.AccidentInput model, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new AccidentService(_db, _clock, new AuditService(_db, _clock));
        var result = await svc.CreateAsync(actor, model, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّل الحادث {result.Value!.Number}."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostAccidentDamage(int id, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new AccidentService(_db, _clock, new AuditService(_db, _clock));
        var result = await svc.PostDamageAsync(actor, id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "رُحّلت قيمة الأضرار مصروفًا على خزينة مكتب المركبة."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseAccident(int id, string? note, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var svc = new AccidentService(_db, _clock, new AuditService(_db, _clock));
        var result = await svc.CloseAsync(actor, id, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُغلق الحادث." : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    // ===== البند ٢١: وثائق التأمين وأقساطها =====

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePolicy(int busId, string? company, string? policyNumber, string? start,
        string? end, decimal totalPremium, int count, string? note, CancellationToken ct)
    {
        DateTime? P(string? v) => DateTime.TryParseExact((v ?? string.Empty).Trim(), "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
        var s0 = P(start) ?? Fmt.ToCairo(_clock.UtcNow).Date;
        var e0 = P(end) ?? s0.AddYears(1);
        var result = await _fleet.CreateInsurancePolicyAsync(User.ToActor(Machine.Describe(HttpContext)), busId, company,
            policyNumber, s0, e0, totalPremium, count, note, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّلت وثيقة تأمين {result.Value!.Company} بأقساطها {result.Value.InstallmentCount}."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PayInstallment(int id, decimal? amount, CancellationToken ct)
    {
        var result = await _fleet.PayInsuranceInstallmentAsync(User.ToActor(Machine.Describe(HttpContext)), id, amount, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "سُدّد القسط وسُجّل مصروفًا على خزينة مكتب الحافلة."
            : result.Error;
        return RedirectToAction(nameof(Documents));
    }

    /// <summary>
    /// صفحة «الوقود» — أمر المالك ٢٩ ديسمبر: الرابط /Fleet/Fuel كان يقود إلى 404، فأُبني الصفحة بدل إخفاء الزر.
    /// جدول تعبئات: التاريخ، الحافلة، اللترات، سعر اللتر، التكلفة، العداد، ملاحظة — مع مجاميع. بلا تصميم جديد.
    /// </summary>
    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> Fuel(int? busId, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var q = _db.FuelLogs.AsNoTracking().Where(f => f.VoidedAtUtc == null);
        if (!actor.SeesAllOffices) q = q.Where(f => f.OfficeId == actor.OfficeId);
        if (busId is int bid) q = q.Where(f => f.BusId == bid);
        var logs = await q.OrderByDescending(f => f.Date).ThenByDescending(f => f.Id).Take(500).ToListAsync(ct);
        var buses = await _db.Buses.AsNoTracking().Select(b => new { b.Id, b.Number }).ToListAsync(ct);
        var names = buses.ToDictionary(b => b.Id, b => b.Number);
        ViewData["BusNames"] = names;
        ViewData["Buses"] = buses.Select(b => new KeyValuePair<int, string>(b.Id, b.Number)).ToList();
        ViewData["BusId"] = busId;
        return View(logs);
    }
}
