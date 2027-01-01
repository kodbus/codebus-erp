using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>إعدادات البرنامج: بيانات الشركة، نسبة الاسترداد، إيقاف البيع، طابعة التذاكر.</summary>
[Authorize]
public class SettingsController : Controller
{
    private readonly SettingsService _settings;
    private readonly OfficeService _offices;
    private readonly BackupService _backup;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly TripService _trips;
    private readonly IAppClock _clock;
    private readonly CustomerService _customers;
    private readonly TicketArchiveService _archive;
    private readonly CodeBus.Core.Services.UiPrefsService _uiPrefs;

    public SettingsController(SettingsService settings, OfficeService offices, BackupService backup,
        CodeBus.Core.Data.CodeBusDbContext db, TripService trips, IAppClock clock, CustomerService customers,
        TicketArchiveService archive, CodeBus.Core.Services.UiPrefsService uiPrefs)
    {
        _uiPrefs = uiPrefs;
        _customers = customers;
        _archive = archive;
        _db = db;
        _trips = trips;
        _clock = clock;
        _settings = settings;
        _offices = offices;
        _backup = backup;
    }

    /// <summary>البند ٧ (طلب المالك ٢٦ ديسمبر): ساعة التقرير الليلي التلقائي.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetNightlyHour(int hour, CancellationToken ct)
    {
        if (hour < 0 || hour > 23) hour = 23;
        await _settings.SetAsync(CodeBus.Web.Infrastructure.NightlyReportWorker.HourKey, hour.ToString(), ct);
        TempData["Success"] = $"ساعة التقرير الليلي صارت {hour}:00 بتوقيت القاهرة، ويُحفظ تلقائيًا في لوحة الإشعارات.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>أرشفة التذاكر: نقل لا حذف — تُعرض التذاكر المؤرشفة ويُرجَع أي منها بنفس بياناته.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> Archive(CancellationToken ct)
    {
        var rows = await _archive.ListAsync(300, ct);
        return View(new CodeBus.Web.Models.ArchiveViewModel
        {
            ArchivableCount = await _archive.ArchivableCountAsync(365, ct),
            ArchivedCount = rows.Count,
            LiveTickets = await _db.Tickets.CountAsync(ct),
            Rows = rows
        });
    }

    /// <summary>تنفيذ الأرشفة: نقل التذاكر الأقدم من سنة إلى جدول الأرشيف في معاملة واحدة.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ArchiveRun(CancellationToken ct)
    {
        var result = await _archive.ArchiveAsync(User.ToActor(Machine.Describe(HttpContext)), 365, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"نُقلت {result.Value!.Moved} تذكرة إلى الأرشيف. الحيّ الآن: {result.Value.Remaining} تذكرة · قبل العملية: {result.Value.TotalBefore}."
            : result.Error;
        return RedirectToAction(nameof(Archive));
    }

    /// <summary>إرجاع تذكرة مؤرشفة إلى الحيّ بنفس بياناتها.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ArchiveRestore(int id, CancellationToken ct)
    {
        var result = await _archive.RestoreAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? result.Value : result.Error;
        return RedirectToAction(nameof(Archive));
    }

    /// <summary>فحص السلامة: يفحص القاعدة والنسخ والترحيل والخزائن والرخص والرحلات ويقول ما يحتاج إصلاحًا.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> Health(CancellationToken ct)
    {
        // مصدر واحد للفحص: HealthCheckService (نفس ما تستخدمه المهمة اليومية وشريط الرئيسية).
        // كان هنا فحص مكرّر يعمل بأمر فحص SQLite ويعرض نص قاعدة خام للمستخدم (تقرير المدقّق ٢٦ ديسمبر).
        var healthSvc = HttpContext.RequestServices.GetRequiredService<HealthCheckService>();
        var checks = new List<CodeBus.Web.Models.HealthViewModel.Check>();
        try
        {
            // أمر ٢٦ ديسمبر: الفحص اليدوي يُخزَّن أيضًا، وإلا بقي الشريط الأحمر على نتيجة قديمة كاذبة.
            var snap = await healthSvc.RunAndStoreAsync("manual", ct);
            checks.AddRange(snap.Items.Select(i2 => new CodeBus.Web.Models.HealthViewModel.Check(
                i2.Title, i2.State, i2.Detail, i2.Link, i2.LinkText)));
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<SettingsController>>()?
                .LogError(ex, "فحص السلامة فشل");
            checks.Add(new CodeBus.Web.Models.HealthViewModel.Check("فحص السلامة", "warn",
                "تعذّر إكمال الفحص. لم يتغيّر شيء، وأُعيد المحاولة عند الضغط مرة أخرى.", "/Settings/Health", "إعادة المحاولة"));
        }

        // آخر فحص تلقائي مخزَّن + ما تغيّر عن الذي قبله (المهمة اليومية ٦:٠٠ ص).
        var lastAuto = await healthSvc.LastAsync(HealthCheckService.AutoSource, ct);
        ViewData["LastAuto"] = lastAuto;
        ViewData["AutoDiff"] = lastAuto is null
            ? null
            : HealthCheckService.Diff(await healthSvc.LastBeforeAsync(lastAuto.RunAtUtc.AddDays(-1), ct), lastAuto);
        ViewData["NextAuto"] = HealthCheckService.NextRunUtc(DateTime.UtcNow);

        return View(new CodeBus.Web.Models.HealthViewModel { Checks = checks, CheckedAtUtc = DateTime.UtcNow });
    }

    /// <summary>صحة الشاشات: من قياس الخادم نفسه — أخطاء آخر الطلبات وأبطأ الصفحات.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public IActionResult ScreenHealth()
    {
        var perf = HttpContext.RequestServices.GetService<PerfTracker>();
        if (perf is null) return View(new CodeBus.Web.Models.ScreenHealthViewModel());
        var recent = perf.Recent();
        var summary = perf.Summary();
        var rows = recent.Select(x => new CodeBus.Web.Models.ScreenHealthViewModel.Row(
            x.Path, Fmt.DateTime12(x.AtUtc), Math.Round(x.Ms, 1), x.Status)).ToList();
        return View(new CodeBus.Web.Models.ScreenHealthViewModel
        {
            TotalRequests = perf.TotalRequests,
            SinceUtc = perf.StartedAtUtc,
            WindowSize = recent.Count,
            Error5xx = rows.Count(r => r.Status >= 500),
            Error4xx = rows.Count(r => r.Status >= 400 && r.Status < 500),
            RecentErrors = rows.Where(r => r.Status >= 400).Take(30).ToList(),
            Slowest = rows.OrderByDescending(r => r.Ms).Take(15).ToList()
        });
    }

    /// <summary>حفظ ساعة إقفال البيع (أمر المالك ٣١ ديسمبر: البيع حتى ٥ صباحًا أو تُغلق الرحلة).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSaleCutoff(int hour, CancellationToken ct)
    {
        var v = Math.Clamp(hour, 0, 12);
        await _settings.SetAsync(CodeBus.Core.Services.SettingsService.SaleCutoffHour, v.ToString(), ct);
        TempData["Success"] = $"حُفظت ساعة إقفال البيع: {v:00}:00 صباحًا من اليوم التالي لانطلاق الرحلة.";
        return RedirectToAction(nameof(Index));
    }

    // أمر المالك ١ يناير: شاشة الإعدادات تُفتح في جلسة التدريب أيضًا (كل الشاشات ما عدا المستخدمين).
    // الحفظ يبقى بصلاحية إدارة المستخدمين — أي أن المدرب يقرأ ولا يعدّل.
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (User.ToActor(Machine.Describe(HttpContext)).Role is not (Role.Owner or Role.Trainer))
            return RedirectToAction("Denied", "Home", new { code = 403 });
        ViewData["Offices"] = await _offices.ListAsync(true, ct);
        // قاعدة المالك ٣١ ديسمبر: آخر ساعة للبيع على الرحلة (افتراضي ٥ صباحًا).
        ViewData["SaleCutoff"] = await CodeBus.Core.Services.SaleWindow.CutoffHourAsync(_settings, ct);
        ViewData["LastBackup"] = _backup.Latest();
        // طلب المالك ٢٦ ديسمبر: درجة حجم الخط الحالية لهذا المستخدم.
        ViewData["FontLevel"] = await _uiPrefs.GetLevelAsync(User.ToActor(Machine.Describe(HttpContext)), ct);
        var today = _clock.UtcNow.Date.AddDays(-1);
        ViewData["BookableTrips"] = await _db.Trips.AsNoTracking()
                .Where(t => t.Status != CodeBus.Core.Domain.TripStatus.Cancelled && t.DepartureAtUtc >= today)
                .OrderBy(t => t.DepartureAtUtc).Take(12).ToListAsync(ct);
        var meId = int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : 0;
        ViewData["OwnerEmail"] = await _db.Users.AsNoTracking()
            .Where(u => u.Id == meId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        var refundPolicy = await new RefundPolicyService(_settings, _db).LoadAsync(ct);
        ViewData["RefundTiers"] = refundPolicy.Tiers;
        ViewData["NoShowPolicy"] = refundPolicy.NoShow;
        ViewData["NoShowEnabled"] = refundPolicy.NoShowEnabled;
        ViewData["TiersEnabled"] = refundPolicy.TiersEnabled;
        ViewData["PreviewTicketId"] = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
            .FirstOrDefaultAsync(_db.Tickets.OrderByDescending(t => t.Id).Select(t => (int?)t.Id));
        return View(await _settings.AllAsync(ct));
    }

    /// <summary>قلب حالة البيع بزر واحد واضح (يعمل / موقوف) — ويسجّل من أوقفه ومتى وكم دقيقة.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleSalesHold(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var now = _clock.UtcNow;
        var on = await _settings.IsSalesHoldAsync(ct);
        var audit = new AuditService(_db, _clock);
        if (!on)
        {
            await _settings.SetAsync(SettingsService.SalesHold, "1", ct);
            await _settings.SetAsync(SettingsService.SalesHoldBy, actor.UserName, ct);
            await _settings.SetAsync(SettingsService.SalesHoldSince, now.ToString("O"), ct);
            audit.Log(actor, "تعليق البيع", "Setting", SettingsService.SalesHold,
                $"أوقف البيع في كل المكاتب — {Fmt.DateTime12(now)} بتوقيت القاهرة.");
            await _db.SaveChangesAsync(ct);
            TempData["Success"] = $"أُوقف البيع الآن — بواسطة {actor.UserName} في {Fmt.DateTime12(now)}.";
        }
        else
        {
            var byName = await _settings.GetAsync(SettingsService.SalesHoldBy, "", ct);
            var sinceTxt = await _settings.GetAsync(SettingsService.SalesHoldSince, "", ct);
            DateTime? since = DateTime.TryParse(sinceTxt, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed.ToUniversalTime() : null;
            var minutes = since is null ? 0 : Math.Max(0, (int)Math.Round((now - since.Value).TotalMinutes));
            await _settings.SetAsync(SettingsService.SalesHold, "0", ct);
            await _settings.SetAsync(SettingsService.SalesHoldBy, "", ct);
            await _settings.SetAsync(SettingsService.SalesHoldSince, "", ct);
            await _settings.SetAsync(SettingsService.SalesHoldLastBy, byName, ct);
            await _settings.SetAsync(SettingsService.SalesHoldLastMinutes, minutes.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
            await _settings.SetAsync(SettingsService.SalesHoldLastEnded, now.ToString("O"), ct);
            audit.Log(actor, "تشغيل البيع", "Setting", SettingsService.SalesHold,
                $"رفع تعليق البيع — كان موقوفًا {(string.IsNullOrWhiteSpace(byName) ? "بلا اسم مسجَّل" : "بواسطة " + byName)} لمدة {Fmt.ArabicSpan(TimeSpan.FromMinutes(minutes))}.");
            await _db.SaveChangesAsync(ct);
            TempData["Success"] = minutes > 0
                ? $"تم تشغيل البيع في كل المكاتب. كان موقوفًا {Fmt.ArabicSpan(TimeSpan.FromMinutes(minutes))}{(string.IsNullOrWhiteSpace(byName) ? "" : " بواسطة " + byName)}."
                : "تم تشغيل البيع في كل المكاتب.";
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>فتح/إغلاق الحجز العام لرحلة — كما في القديمة (بطاقة «حجز الراكب أونلاين» في الإعدادات).</summary>
    [RequireCapability(Capability.ViewTreasury)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBookable(int tripId, CancellationToken ct)
    {
        var result = await _trips.ToggleBookableAsync(User.ToActor(Machine.Describe(HttpContext)), tripId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (result.Value ? "فُتح الحجز العام لهذه الرحلة." : "أُغلق الحجز العام لهذه الرحلة.")
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(string companyName, string companyPhone, string? companyWallet, int refundPercent, string? printerName, int printOffsetMm,
        int holdMinutes, string? paperSize, string? ticketDesign, bool printBy, bool notifyFirstTwo,
        string? wellbeingMessage, decimal? insuranceEmployeePercent, decimal? insuranceCompanyPercent,
        string? companyInstaPayLink, string? companyInstaPayAddress, CancellationToken ct)
    {
        if (refundPercent < 0 || refundPercent > 100)
        {
            TempData["Error"] = "نسبة الاسترداد يجب أن تكون بين 0 و100.";
            return RedirectToAction(nameof(Index));
        }

        await _settings.SetAsync(SettingsService.CompanyName, (companyName ?? string.Empty).Trim(), ct);
        await _settings.SetAsync(SettingsService.CompanyPhone, (companyPhone ?? string.Empty).Trim(), ct);
        await _settings.SetAsync(SettingsService.CompanyWallet, (companyWallet ?? string.Empty).Trim(), ct);
        // أمر المالك ٢:٣٣ ص: رابط إنستاباي وعنوانه على مستوى الشركة (يتقدّم عليه رابط المكتب).
        var ipaLink = (companyInstaPayLink ?? string.Empty).Trim();
        if (ipaLink.Length > 0 && !ipaLink.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ipaLink = "https://" + ipaLink;
        await _settings.SetAsync(SettingsService.CompanyInstaPayLink, ipaLink, ct);
        await _settings.SetAsync(SettingsService.CompanyInstaPayAddress, (companyInstaPayAddress ?? string.Empty).Trim(), ct);
        // فواصل الأسطر تُوحَّد إلى \n حتى لا تصل \r إلى رابط واتساب.
        var wellbeingClean = (wellbeingMessage ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        await _settings.SetAsync(SettingsService.WellbeingMessage,
            string.IsNullOrWhiteSpace(wellbeingClean) ? SettingsService.DefaultWellbeingMessage : wellbeingClean.Trim(), ct);
        await _settings.SetAsync(SettingsService.RefundPercent, refundPercent.ToString(), ct);
        await _settings.SetAsync(SettingsService.PrinterName, (printerName ?? string.Empty).Trim(), ct);
        await _settings.SetAsync(SettingsService.PrintOffsetMm, printOffsetMm.ToString(), ct);
        await _settings.SetAsync(SettingsService.HoldMinutes, Math.Clamp(holdMinutes, 5, 1440).ToString(), ct);
        await _settings.SetAsync(SettingsService.PaperSize, paperSize is "58" or "80" or "a4" ? paperSize : "80", ct);
        await _settings.SetAsync(SettingsService.TicketDesign, ticketDesign is "plain" ? "plain" : "design", ct);
        await _settings.SetAsync(SettingsService.PrintBy, printBy ? "1" : "0", ct);
        if (insuranceEmployeePercent is { } iep)
        {
            if (iep < 0 || iep > 30)
            {
                TempData["Error"] = "نسبة تأمينات الموظف يجب أن تكون بين 0 و30.";
                return RedirectToAction(nameof(Index));
            }
            await _settings.SetAsync(SettingsService.PayrollInsurancePercent,
                iep.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        }
        if (insuranceCompanyPercent is { } icp)
        {
            if (icp < 0 || icp > 50)
            {
                TempData["Error"] = "نسبة تأمينات الشركة يجب أن تكون بين 0 و50.";
                return RedirectToAction(nameof(Index));
            }
            await _settings.SetAsync(SettingsService.PayrollInsuranceCompanyPercent,
                icp.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        }
        await _settings.SetAsync(SettingsService.NotifyFirstTwo, notifyFirstTwo ? "1" : "0", ct);

        TempData["Success"] = "حُفظت الإعدادات.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// البند ٧٠: شرائح رسوم الإلغاء والتغيير (ساعات قبل الانطلاق ← نسبة رسم ٢٠٪–١٠٠٪)
    /// وسياسة عدم الحضور. بلا شرائح = لا رسم، فيبقى السلوك كما هو حتى يضبط المالك الشرائح.
    /// </summary>
    // ===== البند ٣٥: قوالب رسائل واتساب لكل مستند =====

    /// <summary>البند ٣٤: إعدادات البيع — الخصم، منع البيع بأقل من التكلفة، وما يظهر في الفاتورة.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> SalesSettings(CancellationToken ct)
    {
        ViewData["VatPercent"] = await _settings.GetAsync(SalesInvoiceService.VatPercentKey, "14", ct);
        ViewData["DiscountAllowed"] = await _settings.GetAsync(SettingsService.SalesDiscountAllowed, "1", ct) != "0";
        ViewData["MaxDiscount"] = await _settings.GetAsync(SettingsService.SalesMaxDiscountPercent, "", ct);
        ViewData["BlockBelowCost"] = await _settings.GetAsync(SettingsService.SalesBlockBelowCost, "0", ct) == "1";
        ViewData["ShowTaxNumber"] = await _settings.GetAsync(SettingsService.InvoiceShowTaxNumber, "1", ct) != "0";
        ViewData["ShowPhone"] = await _settings.GetAsync(SettingsService.InvoiceShowPhone, "1", ct) != "0";
        ViewData["ShowNote"] = await _settings.GetAsync(SettingsService.InvoiceShowNote, "1", ct) != "0";
        ViewData["CompanyTaxNumber"] = await _settings.GetAsync(SettingsService.CompanyTaxNumber, "", ct);
        // أمر المالك ٢٨ ديسمبر: مدة الوردية بالساعات — بها يُحسب «باقي من وقت الوردية» في بطاقة «ورديتي الآن».
        ViewData["ShiftHours"] = await _settings.GetAsync(SettingsService.ShiftHours, "", ct);
        // البند ٣ (قرار main ٣١ ديسمبر): الحد الأدنى لفرق يُغلق البيع تلقائيًا — الافتراضي ٥ ج.م.
        ViewData["ReadOnlyMinDiff"] = await _settings.GetAsync(SettingsService.ReadOnlyMinDiff,
            SettingsService.DefaultReadOnlyMinDiff.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        return View();
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSalesSettings(string? vatPercent, string? discountAllowed, string? maxDiscountPercent,
        string? blockBelowCost, string? showTaxNumber, string? showPhone, string? showNote, string? companyTaxNumber,
        string? shiftHours, string? readOnlyMinDiff, CancellationToken ct)
    {
        var vat = (vatPercent ?? string.Empty).Trim();
        if (vat.Length > 0 && (!decimal.TryParse(vat, out var v) || v < 0 || v > 100))
        {
            TempData["Error"] = "نسبة الضريبة يجب أن تكون رقمًا بين 0 و100.";
            return RedirectToAction(nameof(SalesSettings));
        }
        var cap = (maxDiscountPercent ?? string.Empty).Trim();
        if (cap.Length > 0 && (!decimal.TryParse(cap, out var c) || c < 0 || c > 100))
        {
            TempData["Error"] = "الحد الأقصى للخصم يجب أن يكون رقمًا بين 0 و100، أو فراغًا لبلا حد.";
            return RedirectToAction(nameof(SalesSettings));
        }
        await _settings.SetAsync(SalesInvoiceService.VatPercentKey, vat.Length > 0 ? vat : "14", ct);
        await _settings.SetAsync(SettingsService.SalesDiscountAllowed, discountAllowed == "1" ? "1" : "0", ct);
        await _settings.SetAsync(SettingsService.SalesMaxDiscountPercent, cap, ct);
        await _settings.SetAsync(SettingsService.SalesBlockBelowCost, blockBelowCost == "1" ? "1" : "0", ct);
        await _settings.SetAsync(SettingsService.InvoiceShowTaxNumber, showTaxNumber == "1" ? "1" : "0", ct);
        await _settings.SetAsync(SettingsService.InvoiceShowPhone, showPhone == "1" ? "1" : "0", ct);
        await _settings.SetAsync(SettingsService.InvoiceShowNote, showNote == "1" ? "1" : "0", ct);
        await _settings.SetAsync(SettingsService.CompanyTaxNumber, (companyTaxNumber ?? string.Empty).Trim(), ct);
        var hours = (shiftHours ?? string.Empty).Trim();
        if (hours.Length > 0 && (!decimal.TryParse(hours, out var h) || h <= 0 || h > 24))
        {
            TempData["Error"] = "مدة الوردية يجب أن تكون ساعات بين 1 و24، أو فراغًا لبلا مدة (وحينها يظهر «غير محدد»).";
            return RedirectToAction(nameof(SalesSettings));
        }
        await _settings.SetAsync(SettingsService.ShiftHours, hours, ct);
        // الحد الأدنى لفرق يُغلق البيع: رقم ≥ ٠، والفراغ يعيد الافتراضي ٥.
        var minDiff = (readOnlyMinDiff ?? string.Empty).Trim();
        if (minDiff.Length > 0 && (!decimal.TryParse(minDiff, out var md) || md < 0 || md > 1000000))
        {
            TempData["Error"] = "الحد الأدنى لفرق القراءة فقط يجب أن يكون رقمًا من صفر إلى مليون، أو فراغًا للافتراضي ٥.";
            return RedirectToAction(nameof(SalesSettings));
        }
        await _settings.SetAsync(SettingsService.ReadOnlyMinDiff,
            minDiff.Length > 0 ? minDiff : SettingsService.DefaultReadOnlyMinDiff.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        TempData["Success"] = "حُفظت إعدادات البيع.";
        return RedirectToAction(nameof(SalesSettings));
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> MessageTemplates(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        return View(new CodeBus.Web.Models.MessageTemplatesViewModel
        {
            Ticket = await _settings.GetAsync(SettingsService.MsgTemplateTicket, SettingsService.DefaultTicketTemplate, ct),
            Trip = await _settings.GetAsync(SettingsService.MsgTemplateTrip, SettingsService.DefaultTripTemplate, ct),
            Invoice = await _settings.GetAsync(SettingsService.MsgTemplateInvoice, SettingsService.DefaultInvoiceTemplate, ct),
            CanManage = Permissions.Has(actor.Role, Capability.ManageUsers)
        });
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMessageTemplates(string? ticket, string? trip, string? invoice, CancellationToken ct)
    {
        await _settings.SetAsync(SettingsService.MsgTemplateTicket, (ticket ?? string.Empty).Replace("\r\n", "\n").Trim(), ct);
        await _settings.SetAsync(SettingsService.MsgTemplateTrip, (trip ?? string.Empty).Replace("\r\n", "\n").Trim(), ct);
        await _settings.SetAsync(SettingsService.MsgTemplateInvoice, (invoice ?? string.Empty).Replace("\r\n", "\n").Trim(), ct);
        TempData["Success"] = "حُفظت قوالب الرسائل.";
        return RedirectToAction(nameof(MessageTemplates));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRefundPolicy(List<string>? tierHours, List<string>? tierPercents, string? noShow, string? noShowEnabled,
        string? tiersEnabled, CancellationToken ct)
    {
        var hours = tierHours ?? new List<string>();
        var percents = tierPercents ?? new List<string>();
        var tiers = new List<RefundPolicyService.Tier>();
        for (var i = 0; i < hours.Count && i < percents.Count; i++)
        {
            var hs = (hours[i] ?? string.Empty).Trim();
            var ps = (percents[i] ?? string.Empty).Trim();
            if (hs.Length == 0 && ps.Length == 0) continue;
            if (!int.TryParse(hs, out var h) || h < 0 || h > 8760)
            {
                TempData["Error"] = "ساعات الشريحة يجب أن تكون رقمًا بين 0 و8760 (ساعة قبل الانطلاق).";
                return RedirectToAction(nameof(Index));
            }
            if (!int.TryParse(ps, out var pc) || pc < 0 || pc > 100)
            {
                TempData["Error"] = "نسبة الرسم في الشريحة يجب أن تكون بين 0 و100.";
                return RedirectToAction(nameof(Index));
            }
            tiers.Add(new RefundPolicyService.Tier(h, pc));
        }
        var policyNoShow = noShow is "forfeit" or "half" or "refund" ? noShow! : "forfeit";
        var enabled = noShowEnabled is "1" or "on" or "true";
        // مفتاح الشرائح (أمر المالك ٣٠ ديسمبر): مطفأ افتراضيًا — لا شرائح تُطبَّق حتى يُفعّله المالك.
        var tiersOn = tiersEnabled is "1" or "on" or "true";
        await new RefundPolicyService(_settings, _db).SaveAsync(tiers, policyNoShow, enabled, tiersOn, ct);
        TempData["Success"] = tiers.Count == 0
            ? "حُفظت السياسة: بلا شرائح، فلا يُخصم رسم إلغاء."
            : $"حُفظت سياسة الإلغاء: {tiers.Count} شرائح — {(tiersOn ? "مفعّلة" : "مطفأة (يُرد كامل المدفوع)")}، وسياسة عدم الحضور: {(enabled ? RefundPolicyService.NoShowName(policyNoShow) : "غير مفعّلة (لا يُرد شيء)")}.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>«تحديث البيانات المرجعية» (قرار المالك ٢٥ ديسمبر): يضمن الدليل القياسي والقوائم القائمة بلا حذف.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefreshReferenceData(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await new ReferenceDataService(_db, _settings, _clock).RefreshAsync(actor, ct);
        TempData["Success"] = $"حُدّثت البيانات المرجعية: أُضيف {result.Added} حسابًا ناقصًا، وصار الدليل {result.Accounts} حسابًا · طرق الدفع {result.PaymentMethods} · تصنيفات العملاء {result.Categories}. لا شيء حُذف ولا عُدّل.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>«تصفير العدّاد»: خط أساس جديد لعدّاد «الجديد» في سجل التدقيق لهذا المستخدم.</summary>
    [RequireCapability(Capability.ViewAudit)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetAuditCounter(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        await new ReferenceDataService(_db, _settings, _clock).ResetAuditCounterAsync(actor.UserId, ct);
        TempData["Success"] = "صُفّر عدّاد «الجديد» في سجل التدقيق: ما قبل الآن يُعدّ مقروءًا.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>القسم ٦: استيراد العملاء من ملف CSV أو لصق نص — معاينة ثم تأكيد.</summary>
    [RequireCapability(Capability.ViewAdmin)]
    public IActionResult Import() => View(new List<ImportRow>());

    /// <summary>قراءة الملف أو النص وبناء المعاينة (لا يُحفظ شيء قبل التأكيد).</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportPreview(IFormFile? file, string? text, CancellationToken ct)
    {
        string raw = string.Empty;
        if (file is not null && file.Length > 0)
        {
            if (file.Length > 2 * 1024 * 1024)
            {
                TempData["Error"] = "الملف أكبر من ٢ ميجابايت.";
                return View("Import", new List<ImportRow>());
            }
            using var reader = new StreamReader(file.OpenReadStream(), System.Text.Encoding.UTF8, true);
            raw = await reader.ReadToEndAsync(ct);
        }
        if (!string.IsNullOrWhiteSpace(text)) raw = text!;
        if (string.IsNullOrWhiteSpace(raw))
        {
            TempData["Error"] = "اختر ملف CSV أو الصق البيانات.";
            return View("Import", new List<ImportRow>());
        }

        var lines = raw.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                       .Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var rows = new List<ImportRow>();
        var existing = (await _customers.CustomersAsync(null, null, ct))
                       .Where(c => !string.IsNullOrWhiteSpace(c.Phone))
                       .GroupBy(c => NormalizePhone(c.Phone!)).ToDictionary(g => g.Key, g => g.First().FullName);

        var start = 0;
        if (lines.Count > 0 && lines[0].Contains("هاتف", StringComparison.Ordinal) || (lines.Count > 0 && lines[0].Contains("phone", StringComparison.OrdinalIgnoreCase)))
            start = 1; // سطر العناوين

        for (var i = start; i < lines.Count; i++)
        {
            var cells = SplitCsv(lines[i]);
            var name = cells.Count > 0 ? cells[0].Trim() : string.Empty;
            var phone = cells.Count > 1 ? cells[1].Trim() : string.Empty;
            var note = cells.Count > 2 ? cells[2].Trim() : null;
            var key = NormalizePhone(phone);
            var status = name.Length < 3 ? "ناقص: الاسم"
                : key.Length < 8 ? "ناقص: الهاتف"
                : existing.ContainsKey(key) ? $"موجود: {existing[key]}"
                : "جديد";
            rows.Add(new ImportRow(i + 1, name, phone, note, status));
        }
        TempData["ImportRows"] = System.Text.Json.JsonSerializer.Serialize(rows);
        return View("Import", rows);
    }

    /// <summary>تأكيد الاستيراد: يضيف الجديد فقط، ولا يمسّ عميلًا موجودًا.</summary>
    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportApply(CancellationToken ct)
    {
        var json = TempData["ImportRows"] as string;
        var rows = string.IsNullOrWhiteSpace(json) ? new List<ImportRow>()
            : System.Text.Json.JsonSerializer.Deserialize<List<ImportRow>>(json) ?? new List<ImportRow>();
        if (rows.Count == 0)
        {
            TempData["Error"] = "لا صفوف للمعاينة — أعد رفع الملف.";
            return RedirectToAction(nameof(Import));
        }

        var actor = User.ToActor(Machine.Describe(HttpContext));
        int added = 0, skipped = 0;
        foreach (var r in rows.Where(x => x.Status == "جديد"))
        {
            var result = await _customers.AddAsync(actor, r.Name, r.Phone, null, r.Note, null, null, ct);
            if (result.Succeeded) added++; else skipped++;
        }
        skipped += rows.Count(x => x.Status != "جديد");
        TempData["Success"] = $"تم الاستيراد: أُضيف {added} عميل · تُخطّي {skipped}.";
        return RedirectToAction(nameof(Import));
    }

    private static string NormalizePhone(string phone)
        => new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());

    private static List<string> SplitCsv(string line)
    {
        var cells = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        foreach (var ch in line)
        {
            if (ch == '"') { inQuotes = !inQuotes; continue; }
            if (ch == ',' && !inQuotes) { cells.Add(current.ToString()); current.Clear(); continue; }
            current.Append(ch);
        }
        cells.Add(current.ToString());
        return cells;
    }

    /// <summary>رفع/حذف صورة QR فودافون كاش للشركة — المالك فقط.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ViewAdmin)]
    public async Task<IActionResult> UploadVodafoneQr(IFormFile? qr, bool remove, CancellationToken ct)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "App_Data", "pay-qr");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "vodafone-qr.img");
        if (remove)
        {
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            await _settings.SetAsync(SettingsService.VodafoneQrFile, "", ct);
            TempData["Success"] = "حُذفت صورة QR.";
            return RedirectToAction(nameof(Index));
        }
        if (qr is null || qr.Length == 0)
        {
            TempData["Error"] = "اختر صورة QR أولًا.";
            return RedirectToAction(nameof(Index));
        }
        var ext = Path.GetExtension(qr.FileName).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
        {
            TempData["Error"] = "الصيغة غير مدعومة — ارفع PNG أو JPG.";
            return RedirectToAction(nameof(Index));
        }
        if (qr.Length > 3 * 1024 * 1024)
        {
            TempData["Error"] = "الصورة كبيرة — الحد ٣ م.ب.";
            return RedirectToAction(nameof(Index));
        }
        await using (var fs = System.IO.File.Create(path)) await qr.CopyToAsync(fs, ct);
        await _settings.SetAsync(SettingsService.VodafoneQrFile, "set", ct);
        TempData["Success"] = "حُفظت صورة QR — تظهر الآن في كل روابط الدفع.";
        return RedirectToAction(nameof(Index));
    }
}
