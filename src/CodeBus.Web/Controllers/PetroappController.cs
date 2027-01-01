using System.Text.Json;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تعبئات السولار مع بتروآب: إدخال يدوي الآن، ومهيّأة لسحب البيانات من واجهة بتروآب لاحقًا.
/// كل تعبئة: مدين «مصروف سولار الحافلات» بمركز تكلفة الأتوبيس + مدين «عمولات بتروآب» / دائن المورد «بتروآب».
/// </summary>
[Authorize]
[RequireCapability(Capability.ImportPetroApp)]
public class PetroappController : Controller
{
    private readonly FuelFillService _fills;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;
    private readonly PetroAppCredentials _creds;
    private readonly AuditService _audit;
    private readonly PetroAppFetcher _fetcher;
    private readonly PetroAppKick _kick;
    private readonly PushRateLimiter _limiter;
    private readonly PetroAppLinkCode _linkCode;

    public PetroappController(FuelFillService fills, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock,
        SettingsService settings, PetroAppCredentials creds, AuditService audit, PetroAppFetcher fetcher, PetroAppKick kick, PushRateLimiter limiter, PetroAppLinkCode linkCode)
    {
        _fills = fills; _db = db; _clock = clock; _settings = settings; _creds = creds; _audit = audit; _fetcher = fetcher; _kick = kick; _limiter = limiter; _linkCode = linkCode;
    }

    /// <summary>
    /// تشغيل/إيقاف مسار دفع الجلسة (أمر المالك ٢٨ ديسمبر: «الاثنان معًا» — طريق الملف يبقى عاملًا دائمًا).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SessionPath(string? on, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var enabled = on == "1";
        await _settings.SetAsync("petroapp.sessionEnabled", enabled ? "1" : "0", ct);
        _audit.Log(actor, enabled ? "تشغيل دفع جلسة بتروآب" : "إيقاف دفع جلسة بتروآب", "PetroAppState", null,
            enabled ? "صار مسار الجلسة مفعّلًا، وطريق ملف JSON باقٍ." : "أُوقف مسار الجلسة، وبقي طريق ملف JSON.");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = enabled
            ? "تم تفعيل دفع الجلسة. طريق ملف التعبئات باقٍ كخطة بديلة."
            : "أُوقف دفع الجلسة. الاستيراد من ملف JSON يعمل كما هو.";
        return RedirectToAction(nameof(Link));
    }

    /// <summary>مسار الجلسة/الرمز معطّل بقرار main ٢٨ ديسمبر: البيانات وحدها تنتقل عبر ملف JSON.</summary>
    private async Task<bool> SessionPathEnabledAsync(CancellationToken ct)
        => string.Equals(await _settings.GetAsync("petroapp.sessionEnabled", "0", ct), "1", StringComparison.Ordinal);

    public async Task<IActionResult> Index(string? from, string? to, int? busId, string? tab, int? page = null, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // شاشة بتروآب: المالك والمدير يريان كل شيء، ودور «استيراد بتروآب» يرى زر الاستيراد وحده.
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer or Role.PetroAppImport))
            return RedirectToAction("Denied", "Home", new { code = 403, title = "غير مصرح لك بفتح هذه الشاشة", message = "شاشة بتروآب للمالك وحده." });
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        DateTime? fromDate = DateTime.TryParseExact(from ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var fd) ? fd : null;
        DateTime? toDate = DateTime.TryParseExact(to ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var td) ? td : null;

        var rows = await _fills.ListAsync(officeId, fromDate, toDate, ct);
        if (busId is > 0) rows = rows.Where(r => r.Fill.BusId == busId).ToList();
        var buses = (await _db.Buses.AsNoTracking().Where(b => officeId == null || b.OfficeId == officeId)
                .OrderBy(b => b.Number).ToListAsync(ct));
        ViewData["Buses"] = buses;
        ViewData["BusId"] = busId;
        // تبويبات صفحة «بتروآب»: الربط · التعبئات · الجلب
        var actorTab = actor;
        var state = await new PetroAppStateService(_db, _clock).GetAsync(ct);
        ViewData["State"] = state;
        ViewData["Batches"] = await _db.PetroAppBatches.AsNoTracking().OrderByDescending(b => b.Id).Take(10).ToListAsync(ct);
        // أمر المالك ٢٨ ديسمبر: «التواريخ دي قديمة» — الأحدث أولًا (التاريخ ثم رقم الفاتورة)، مع عدد النتائج وترقيم صفحات بدل اقتطاع ٥٠.
        const int fillsPageSize = 50;
        var importedTotal = await _db.PetroAppFills.AsNoTracking().CountAsync(ct);
        var importedPages = Math.Max(1, (int)Math.Ceiling(importedTotal / (double)fillsPageSize));
        var fillsPage = Math.Min(Math.Max(1, page ?? 1), importedPages);
        ViewData["Imported"] = await _db.PetroAppFills.AsNoTracking()
            .OrderByDescending(f => f.AtUtc).ThenByDescending(f => f.InvoiceNumber)
            .Skip((fillsPage - 1) * fillsPageSize).Take(fillsPageSize).ToListAsync(ct);
        ViewData["ImportedTotal"] = importedTotal;
        ViewData["FillsPage"] = fillsPage;
        ViewData["FillsPages"] = importedPages;
        ViewData["FillsPageSize"] = fillsPageSize;
        // العدّاد الأحمر: الصفوف التي لا قرار لها فقط — المربوطة والمستبعدة لا تُعدّ (أمر المالك ٢٩ ديسمبر).
        ViewData["Unmapped"] = await _db.PetroAppFills.AsNoTracking().CountAsync(f => f.BusId == null && f.ExcludedAtUtc == null, ct);
        ViewData["Buses"] = await _db.Buses.AsNoTracking().Where(b => b.IsActive)
            .OrderBy(b => b.Number).ToListAsync(ct);
        ViewData["IsOwner"] = actor.Role == Role.Owner;
        var sessionInfo = await _creds.GetSessionAsync(ct);
        var (pu, pp, pak, pc) = (sessionInfo.User, sessionInfo.Pass, sessionInfo.ApiKey, sessionInfo.Cookies);
        ViewData["SessionPathEnabled"] = await SessionPathEnabledAsync(ct);
        ViewData["AutoPost"] = string.Equals(await _settings.GetAsync("petroapp.autoPost", "0", ct), "1", StringComparison.Ordinal);
        ViewData["LinkCode"] = actorTab.Role == Role.Owner && await SessionPathEnabledAsync(ct) ? await _linkCode.CurrentAsync(ct) : null;
        ViewData["HasToken"] = sessionInfo.HasToken;
        ViewData["HasFingerprint"] = sessionInfo.HasFingerprint;
        ViewData["IsOwner"] = actorTab.Role == Role.Owner;
        ViewData["HasApiKey"] = !string.IsNullOrWhiteSpace(sessionInfo.ApiKey);
        ViewData["PushBookmarklet"] = actorTab.Role == Role.Owner && !string.IsNullOrWhiteSpace(sessionInfo.ApiKey)
            ? BuildPushBookmarklet(sessionInfo.ApiKey!)
            : null;
        ViewData["MaskedUser"] = PetroAppCredentials.Mask(pu);
        ViewData["MaskedPass"] = string.IsNullOrWhiteSpace(pp) ? "— لم يُضبط —" : "••••••••";
        ViewData["HasApiKey"] = !string.IsNullOrWhiteSpace(pak);
        ViewData["HasCookies"] = !string.IsNullOrWhiteSpace(pc);
        var importer = ImportService();
        ViewData["Standard"] = await importer.StandardPer100Async(ct);
        ViewData["Tolerance"] = await importer.TolerancePercentAsync(ct);
        ViewData["Consumption"] = await importer.ConsumptionAsync(_clock.UtcNow.AddDays(-30), _clock.UtcNow.AddDays(1), ct);
        var importOnly = actorTab.Role == Role.PetroAppImport;
        ViewData["ImportOnly"] = importOnly;
        ViewData["Tab"] = importOnly ? "fills" : (tab is "link" or "fetch" ? tab : "fills");
        ViewData["From"] = from ?? "";
        ViewData["To"] = to ?? "";
        ViewData["CanAdd"] = Permissions.Has(actor.Role, Capability.AddTreasuryEntry);
        ViewData["Suppliers"] = await _db.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync(ct);
        return View(rows);
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: «اجلب تاريخ أمس واليوم واحذف الباقي».
    /// ثلاث خطوات آمنة: معاينة (كم صفًا) ثم تصدير ملف احتياطي ثم حذف مشروط بمطابقة العدد.
    /// لا يمسّ FuelLogs ولا القيود ولا أي سجل آخر: صفوف الاستيراد وحدها (جدول PetroAppFills).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PurgePreview(string? cutoff, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var cut = PurgeCutoff(cutoff);
        var rows = await _db.PetroAppFills.AsNoTracking().Where(f => f.AtUtc < cut).ToListAsync(ct);
        var byDate = rows.GroupBy(r => Fmt.ToCairo(r.AtUtc).ToString("yyyy-MM-dd"))
            .OrderBy(g => g.Key)
            .Select(g => new { date = g.Key, count = g.Count(), litres = g.Sum(x => x.Litres), cost = g.Sum(x => x.Cost) })
            .ToList();
        return Json(new
        {
            cutoffUtc = cut.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            toDelete = rows.Count,
            kept = await _db.PetroAppFills.AsNoTracking().CountAsync(f => f.AtUtc >= cut, ct),
            litres = rows.Sum(r => r.Litres),
            cost = rows.Sum(r => r.Cost),
            posted = rows.Count(r => r.FuelLogId != null),
            byDate
        });
    }

    [HttpGet]
    public async Task<IActionResult> ExportBefore(string? cutoff, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var cut = PurgeCutoff(cutoff);
        var rows = await _db.PetroAppFills.AsNoTracking().Where(f => f.AtUtc < cut).OrderBy(f => f.AtUtc).ThenBy(f => f.Id).ToListAsync(ct);
        var json = JsonSerializer.Serialize(new
        {
            exportedAtUtc = _clock.UtcNow,
            cutoffUtc = cut,
            count = rows.Count,
            litres = rows.Sum(r => r.Litres),
            cost = rows.Sum(r => r.Cost),
            rows
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var name = $"petroapp-before-{cut:yyyyMMdd}-{_clock.UtcNow:yyyyMMdd-HHmmss}.json";
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "App_Data");
        Directory.CreateDirectory(dir);
        await System.IO.File.WriteAllTextAsync(Path.Combine(dir, name), json, ct);
        _audit.Log(actor, "تصدير تعبئات بتروآب", "PetroAppFill", "*", $"{rows.Count} صفًا قبل {cut:yyyy-MM-dd} — الملف {name}");
        return File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", name);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PurgeBefore(string? cutoff, int expect, string? confirm, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        if (!string.Equals(confirm, "PURGE", StringComparison.Ordinal))
            return BadRequest(new { error = "تأكيد الحذف مطلوب (PURGE)." });
        var cut = PurgeCutoff(cutoff);
        var rows = await _db.PetroAppFills.Where(f => f.AtUtc < cut).OrderBy(f => f.AtUtc).ToListAsync(ct);
        if (rows.Count != expect)
            return BadRequest(new { error = $"العدد تغيّر: الآن {rows.Count} بدل {expect}. أعد التصدير قبل الحذف." });
        var json = JsonSerializer.Serialize(new
        {
            exportedAtUtc = _clock.UtcNow,
            cutoffUtc = cut,
            count = rows.Count,
            rows
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var name = $"petroapp-purged-{cut:yyyyMMdd}-{_clock.UtcNow:yyyyMMdd-HHmmss}.json";
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "App_Data");
        Directory.CreateDirectory(dir);
        await System.IO.File.WriteAllTextAsync(Path.Combine(dir, name), json, ct);
        _db.PetroAppFills.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "حذف تعبئات بتروآب المستوردة", "PetroAppFill", "*", $"حُذف {rows.Count} صفًا تاريخها قبل {cut:yyyy-MM-dd} — نسخة {name}");
        return Json(new { deleted = rows.Count, remaining = await _db.PetroAppFills.CountAsync(ct), backup = name });
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر («الصح نفذه»): عكس الأثر المالي لدفعة الحذف، بلا حذف أي سجل.
    /// ١) نسخة احتياطية جديدة قبل أي كتابة. ٢) قيد عكسي واحد يقلب مدين/دائن القيد الأصلي.
    /// ٣) إبطال سطور التعبئة (VoidedAtUtc) فلا تُحتسب في أي مجموع. القيود الأصلية تبقى في الدفاتر.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReversePurgeBatch(string? file, string? confirm, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        if (!string.Equals(confirm, "REVERSE", StringComparison.Ordinal))
            return BadRequest(new { error = "تأكيد العكس مطلوب (REVERSE)." });
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "App_Data");
        var path = string.IsNullOrWhiteSpace(file)
            ? Directory.EnumerateFiles(dir, "petroapp-before-*.json").OrderByDescending(x => x).FirstOrDefault()
            : Path.Combine(dir, Path.GetFileName(file!));
        if (path is null || !System.IO.File.Exists(path))
            return BadRequest(new { error = "ملف التصدير غير موجود في App_Data." });

        using var doc = JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(path, ct));
        var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
        static int? IntProp(JsonElement e, string name)
        {
            foreach (var pr in e.EnumerateObject())
                if (string.Equals(pr.Name, name, StringComparison.OrdinalIgnoreCase) && pr.Value.ValueKind == JsonValueKind.Number)
                    return pr.Value.GetInt32();
            return null;
        }
        static decimal DecProp(JsonElement e, string name)
        {
            foreach (var pr in e.EnumerateObject())
                if (string.Equals(pr.Name, name, StringComparison.OrdinalIgnoreCase) && pr.Value.ValueKind == JsonValueKind.Number)
                    return pr.Value.GetDecimal();
            return 0m;
        }
        var ids = rows.Select(r => IntProp(r, "FuelLogId")).Where(x => x is > 0).Select(x => x!.Value).Distinct().ToList();
        var liveIds = await _db.PetroAppFills.AsNoTracking().Where(f => f.FuelLogId != null).Select(f => f.FuelLogId!.Value).ToListAsync(ct);
        var targets = await _db.FuelLogs.Where(f => ids.Contains(f.Id) && f.VoidedAtUtc == null && !liveIds.Contains(f.Id)).ToListAsync(ct);
        if (targets.Count == 0) return BadRequest(new { error = "لا سطور تعبئة سارية مطابقة — قد يكون العكس نُفِّذ قبله." });

        var cost = targets.Sum(t => t.Cost);
        var fee = targets.Sum(t => t.Commission);
        var acc = new AccountingService(_db, _clock, _audit, _settings);
        var tbBefore = await acc.TrialBalanceAsync(ct);

        // نسخة احتياطية قبل أي كتابة
        var bk = Path.Combine(dir, $"petroapp-reversal-{_clock.UtcNow:yyyyMMdd-HHmmss}.json");
        await System.IO.File.WriteAllTextAsync(bk, JsonSerializer.Serialize(new
        {
            atUtc = _clock.UtcNow,
            sourceFile = Path.GetFileName(path),
            count = targets.Count,
            litres = targets.Sum(t => t.Litres),
            cost, fee,
            fuelLogs = targets.Select(t => new { t.Id, t.BusId, t.Date, t.Litres, t.Cost, t.Commission, t.ExternalRef })
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), ct);

        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        var memo = $"عكس أثر تعبئات بتروآب المستوردة (١–٢٦ ديسمبر) — {targets.Count} تعبئة · {targets.Sum(t => t.Litres).ToString("0.###")} لتر · أمر المالك ٢٨ ديسمبر";
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
        {
            (FuelFillService.SupplierAccount, decimal.Round(cost + fee, 2), 0m, "إلغاء مستحق بتروآب عن التعبئات الملغاة"),
            (FuelFillService.DieselAccount, 0m, decimal.Round(cost, 2), "إلغاء مصروف سولار الحافلات"),
        };
        if (fee > 0) lines.Add((FuelFillService.CommissionAccount, 0m, decimal.Round(fee, 2), "إلغاء عمولات بتروآب"));
        var entry = await acc.AddEntryAsync(actor, today, memo, lines, null, ct);
        if (!entry.Succeeded) return BadRequest(new { error = "تعذّر القيد العكسي: " + entry.Error, backup = Path.GetFileName(bk) });

        foreach (var t in targets)
        {
            t.VoidedAtUtc = _clock.UtcNow;
            t.VoidedByUserId = actor.UserId;
            t.VoidReason = "عكس أثر استيراد بتروآب ١–٢٦ ديسمبر — أمر المالك ٢٨ ديسمبر";
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "قيد عكسي لتعبئات بتروآب", "JournalEntry", entry.Value!.Id.ToString(),
            $"{targets.Count} تعبئة — {Fmt.Money(cost)} سولار + {Fmt.Money(fee)} عمولة — نسخة {Path.GetFileName(bk)}");
        await _db.SaveChangesAsync(ct);
        var tbAfter = await acc.TrialBalanceAsync(ct);
        return Json(new
        {
            backup = Path.GetFileName(bk),
            voided = targets.Count,
            litres = targets.Sum(t => t.Litres),
            cost, fee,
            reference = entry.Value!.Reference,
            entryId = entry.Value!.Id,
            memo,
            tbBefore = new { tbBefore.TotalDebit, tbBefore.TotalCredit },
            tbAfter = new { tbAfter.TotalDebit, tbAfter.TotalCredit },
            balanced = Math.Abs(tbAfter.TotalDebit - tbAfter.TotalCredit) < 0.005m
        });
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: ربط تعبئة مستوردة بحافلة يدويًا حين لا تحمل الفاتورة لوحة صالحة.
    /// يوسم الربط في سجل التدقيق، ثم يُرحّل التعبئة عبر نفس مسار «ترحيل المتأخرة» (قيد متوازن على مركز تكلفة الحافلة).
    /// لا يربط إن كانت مرحَّلة أصلًا، ولا يخمّن حافلة.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkFill(string? invoice, string? busNumber, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var inv = (invoice ?? string.Empty).Trim();
        var bn = (busNumber ?? string.Empty).Trim();
        if (inv.Length == 0 || bn.Length == 0) return BadRequest(new { error = "رقم الفاتورة ورقم الحافلة مطلوبان." });
        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) return BadRequest(new { error = "لا تعبئة برقم الفاتورة هذا." });
        if (fill.FuelLogId is not null) return BadRequest(new { error = "التعبئة مرحَّلة بقيد بالفعل — لا تُعاد." });
        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Number == bn, ct);
        if (bus is null) return BadRequest(new { error = "لا حافلة بهذا الرقم." });
        // إن كانت موسومة «غير منسوبة»: يُعكس قيد «غير منسوبة» أولًا ثم تُرحَّل على الحافلة المختارة.
        if (fill.ExcludedAtUtc is not null)
        {
            var back = await ImportService().UnexcludeAsync(actor, inv, ct);
            if (!back.Succeeded) { TempData["Error"] = back.Error; return RedirectToAction(nameof(Index), new { tab = "fills" }); }
        }

        fill.BusId = bus.Id;
        fill.OfficeId = bus.OfficeId;
        _audit.Log(actor, "ربط تعبئة بتروآب بحافلة (يدوي)", "PetroAppFill", fill.Id.ToString(),
            $"فاتورة {fill.InvoiceNumber} => حافلة {bus.Number} ({bus.PlateNumber}) - {fill.Litres} لتر - {Fmt.Money(fill.Cost)}");
        await _db.SaveChangesAsync(ct);
        var posted = await ImportService().PostPendingAsync(actor, ct);
        var acc = new AccountingService(_db, _clock, _audit, _settings);
        var tb = await acc.TrialBalanceAsync(ct);
        var after = await _db.PetroAppFills.AsNoTracking().FirstAsync(f => f.Id == fill.Id, ct);
        return Json(new
        {
            invoice = after.InvoiceNumber,
            bus = bus.Number,
            busPlate = bus.PlateNumber,
            costCenter = bus.CostCenter,
            fuelLogId = after.FuelLogId,
            posted = posted.Succeeded ? posted.Value!.Posted : -1,
            stillUnmapped = await _db.PetroAppFills.CountAsync(f => f.BusId == null, ct),
            tbDebit = tb.TotalDebit, tbCredit = tb.TotalCredit,
            balanced = Math.Abs(tb.TotalDebit - tb.TotalCredit) < 0.005m
        });
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: «رقم اللوحة 481 — عدّلها». يضع لوحة على صف مستورد كان بلا لوحة.
    /// يمسّ حقل اللوحة وحده (لا مبالغ ولا قيود ولا صفوفًا أخرى)، ويوسم التعديل في سجل التدقيق.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetFillPlate(string? invoice, string? plate, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var inv = (invoice ?? string.Empty).Trim();
        var newPlate = (plate ?? string.Empty).Trim();
        if (inv.Length == 0) return BadRequest(new { error = "رقم الفاتورة مطلوب." });
        if (!PetroAppImportService.PlateIsReal(newPlate))
            return BadRequest(new { error = "النص ليس لوحة (لا يحتوي رقمًا)." });
        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) return BadRequest(new { error = "لا تعبئة برقم الفاتورة هذا." });
        var oldPlate = fill.PlateNumber;
        fill.PlateNumber = newPlate;
        _audit.Log(actor, "تعديل لوحة تعبئة بتروآب", "PetroAppFill", fill.Id.ToString(),
            $"فاتورة {inv}: «{oldPlate ?? "بلا لوحة"}» => «{newPlate}»");
        await _db.SaveChangesAsync(ct);
        var acc = new AccountingService(_db, _clock, _audit, _settings);
        var tb = await acc.TrialBalanceAsync(ct);
        return Json(new
        {
            invoice = fill.InvoiceNumber,
            plate = fill.PlateNumber,
            busId = fill.BusId,
            fuelLogId = fill.FuelLogId,
            tbDebit = tb.TotalDebit, tbCredit = tb.TotalCredit,
            balanced = Math.Abs(tb.TotalDebit - tb.TotalCredit) < 0.005m
        });
    }

    /// <summary>
    /// تشخيص للمالك وحده: يعيد شكل رد البوابة (أسماء الحقول وقيمة أول صف) لمعرفة حقل صورة العدّاد.
    /// قراءة فقط: لا يكتب شيئًا ولا يستورد.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> FetchRaw(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var session = await _creds.GetSessionAsync(ct);
        if (!session.Ready) return BadRequest(new { error = "لا جلسة محفوظة للبوابة." });
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var res = await _fetcher.FetchAsync(session.Token, session.Fingerprint, session.Cookies, today, ct);
        if (!res.Ok) return BadRequest(new { error = res.Error, status = res.Status });
        var body = res.Html ?? "";
        var keys = new List<string>();
        string? sample = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var rows = PetroAppFetcher.RowsPublic(doc.RootElement).ToList();
            if (rows.Count > 0)
            {
                keys = rows[0].EnumerateObject().Select(p => p.Name).ToList();
                sample = rows[0].GetRawText();
            }
            return Json(new { status = res.Status, length = body.Length, rowCount = rows.Count, keys, sample = sample?.Length > 1200 ? sample[..1200] : sample });
        }
        catch (Exception ex)
        {
            return Json(new { status = res.Status, length = body.Length, parseError = ex.Message, head = body.Length > 600 ? body[..600] : body });
        }
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: «اجلب صورة العدّاد من بتروآب للبرنامج».
    /// يقرأ نافذة أمس واليوم من البوابة ويضع رابط صورة العدّاد على الصفوف المستوردة الموجودة (حقل الصورة وحده).
    /// لا يمسّ مبالغ ولا قيودًا ولا ربطًا، ويرفض أي نص مكان صورة.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BackfillMeterImages(int? days, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var session = await _creds.GetSessionAsync(ct);
        if (!session.Ready) return BadRequest(new { error = "لا جلسة محفوظة للبوابة." });
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var span = Math.Clamp(days ?? 2, 1, 14);
        var res = await _fetcher.FetchAsync(session.Token, session.Fingerprint, session.Cookies, today.AddDays(-(span - 1)), today, ct);
        if (!res.Ok) return BadRequest(new { error = res.Error, status = res.Status });
        var rows = PetroAppFetcher.ParseJson(res.Html);
        if (rows.Count == 0) rows = PetroAppFetcher.ParseRows(res.Html);
        var byInvoice = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var r in rows) byInvoice[r.Invoice] = r.OdoImage;
        var fills = await _db.PetroAppFills.ToListAsync(ct);
        int with = 0, without = 0, notInGateway = 0, updated = 0;
        foreach (var f in fills)
        {
            if (!byInvoice.TryGetValue(f.InvoiceNumber, out var img)) { notInGateway++; continue; }
            if (string.IsNullOrWhiteSpace(img)) { without++; continue; }
            with++;
            if (!string.Equals(f.MeterImageUrl, img, StringComparison.Ordinal)) { f.MeterImageUrl = img; updated++; }
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "جلب صور عدّاد بتروآب", "PetroAppFill", "*",
            $"صفوف البوابة {rows.Count} · عندنا {fills.Count} · بصورة {with} · بلا صورة {without} · غير موجود بالبوابة {notInGateway} · حُدِّث {updated}");
        return Json(new { gatewayRows = rows.Count, fills = fills.Count, withImage = with, withoutImage = without, notInGateway, updated });
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: العمولة غير الظاهرة. النسبة في كل فواتير بتروآب ثابتة ٠٫٩١٢٪ من التكلفة
    /// (٤٧٫٩٧ ÷ ٥٢٦٠ = ٣٢٫٢٨ ÷ ٣٥٣٩٫٢٥ = ٠٫٠٠٩١٢٠). تُطبَّق على الصفوف التي جاءت عمولتها صفرًا فقط.
    /// تمسّ حقل العمولة وحده — لا مبالغ ولا قيود ولا ربط.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyServiceFeeRate(decimal? ratePercent, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var pct = ratePercent ?? 0.912m;
        if (pct <= 0m || pct >= 100m) return BadRequest(new { error = "نسبة غير معقولة." });
        var rows = await _db.PetroAppFills.Where(f => f.ServiceFee == 0m && f.Cost > 0m).ToListAsync(ct);
        foreach (var f in rows) f.ServiceFee = decimal.Round(f.Cost * pct / 100m, 2);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تطبيق نسبة عمولة بتروآب", "PetroAppFill", "*",
            $"نسبة {pct}% على {rows.Count} صفًا عمولتها صفر — الإجمالي {Fmt.Money(rows.Sum(r => r.ServiceFee))}");
        return Json(new { rate = pct, rows = rows.Count, totalFee = rows.Sum(r => r.ServiceFee), sample = rows.Select(r => new { r.InvoiceNumber, r.Cost, r.ServiceFee }).Take(5) });
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر (أجاب «نعم»): قيد تسوية للعمولة التي سُجّلت صفرًا قبل إصلاح الجالب.
    /// مدين ٥٠٩٠ عمولات بتروآب / دائن ٢٠١٠ موردون — لا حذف ولا تعديل لأي قيد أصلي.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostCommissionAdjustment(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        var invoices = new[] { "11153400", "11158903" };
        var rows = await _db.PetroAppFills.Where(f => invoices.Contains(f.InvoiceNumber) && f.ServiceFee > 0m).ToListAsync(ct);
        if (rows.Count == 0) return BadRequest(new { error = "لا صفوف بعمولة تحتاج تسوية." });
        var total = rows.Sum(r => r.ServiceFee);
        var acc = new AccountingService(_db, _clock, _audit, _settings);
        var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
        var memo = "تسوية عمولة بتروآب الناقصة — " + string.Join(" · ", rows.Select(r => $"فاتورة {r.InvoiceNumber}: {Fmt.Money(r.ServiceFee)}"));
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
        {
            (FuelFillService.CommissionAccount, decimal.Round(total, 2), 0m, "عمولة بتروآب — تسوية"),
            (FuelFillService.SupplierAccount, 0m, decimal.Round(total, 2), "مستحق بتروآب — تسوية عمولة"),
        };
        var res = await acc.AddEntryAsync(actor, today, memo, lines, null, ct);
        if (!res.Succeeded) return BadRequest(new { error = res.Error });
        var tb = await acc.TrialBalanceAsync(ct);
        return Json(new { reference = res.Value!.Reference, entryId = res.Value!.Id, amount = total,
            invoices = rows.Select(r => new { r.InvoiceNumber, r.ServiceFee }),
            tbDebit = tb.TotalDebit, tbCredit = tb.TotalCredit,
            balanced = Math.Abs(tb.TotalDebit - tb.TotalCredit) < 0.005m });
    }

    /// <summary>
    /// أمر المالك ٢٨ ديسمبر: خانة يدوية لقراءة العدّاد. لا تعبئة تلقائية ولا تخمين —
    /// يكتبها المالك أو المكتب، ويُسجَّل من كتبها ومتى في سجل التدقيق.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetFillOdometer(string? invoice, int? km, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var inv = (invoice ?? string.Empty).Trim();
        if (inv.Length == 0) return BadRequest(new { error = "رقم الفاتورة مطلوب." });
        if (km is < 0 or > 10_000_000) return BadRequest(new { error = "قراءة عدّاد غير معقولة." });
        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) return BadRequest(new { error = "لا تعبئة بهذه الفاتورة." });
        var old = fill.OdometerKm;
        fill.OdometerKm = km;
        _audit.Log(actor, "قراءة عدّاد يدوية لتعبئة بتروآب", "PetroAppFill", fill.Id.ToString(),
            $"فاتورة {inv}: {(old is null ? "—" : old.ToString())} => {(km is null ? "فارغ" : km.ToString())}");
        await _db.SaveChangesAsync(ct);
        return Json(new { invoice = inv, odometerKm = fill.OdometerKm, by = actor.UserName });
    }

    /// <summary>تاريخ القطع محليًا (القاهرة) ثم إلى UTC. الافتراضي: بداية اليوم.</summary>
    private static DateTime PurgeCutoff(string? cutoff)
    {
        if (DateTime.TryParseExact(cutoff ?? "", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            return Fmt.FromCairo(d.Date);
        return Fmt.FromCairo(DateTime.UtcNow.Date);
    }

    [RequireCapability(Capability.AddTreasuryEntry)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int busId, string? date, decimal litres, decimal amount, decimal commission,
        int? odometerKm, string? note, int? supplierId, string? externalRef, CancellationToken ct)
    {
        var result = await _fills.AddAsync(User.ToActor(Machine.Describe(HttpContext)), busId, date, litres, amount,
            commission, odometerKm, note, supplierId, externalRef, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"سُجّلت تعبئة {Fmt.Int((int)result.Value!.Litres)} لتر بمبلغ {Fmt.Money(result.Value!.Cost)} ورُحّلت قيدًا على حساب سولار الحافلات."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }
    /// <summary>
    /// زر المفضلة: يبحث عن رمز الجلسة (JWT) في تخزين صفحة البوابة، ثم يرسله إلى /Petroapp/PushSession
    /// برأس X-Api-Key، ويعرض للمالك نتيجة عربية واضحة. لا يكتب الرمز في أي مكان ولا يحفظه.
    /// </summary>
    public static string BuildPushBookmarklet(string apiKey)
    {
        const string endpoint = "https://codebus.doasp.net/Petroapp/PushSession";
        var key = apiKey.Replace("\\", "\\\\").Replace("'", "\\'");
        var js = "(function(){"
            + "var t=null;try{var i,k,v;"
            + "for(i=0;i<localStorage.length;i++){k=localStorage.key(i);v=localStorage.getItem(k)||'';"
            + "if(/^ey[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}/.test(v)){t=v;break;}"
            + "if(/token|auth|jwt/i.test(k)){try{var o=JSON.parse(v);var f=o&&(o.token||o.access_token||o.accessToken);if(f&&typeof f==='string'){t=f;break;}}catch(e){}"
            + "if(/^ey[A-Za-z0-9_-]{8,}/.test(v)){t=v;break;}}}"
            + "if(!t){for(i=0;i<sessionStorage.length;i++){k=sessionStorage.key(i);v=sessionStorage.getItem(k)||'';"
            + "if(/^ey[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}/.test(v)){t=v;break;}}}}catch(e){}"
            + "if(!t){alert('لم أجد رمز الجلسة في هذه الصفحة. افتح صفحة الفواتير داخل بتروآب ثم اضغط الزر مرة أخرى.');return;}"
            + "fetch('" + endpoint + "',{method:'POST',headers:{'Content-Type':'application/json','X-Api-Key':'" + key + "'},"
            + "body:JSON.stringify({token:t})})"
            + ".then(function(r){return r.json().then(function(j){return {s:r.status,j:j};});})"
            + ".then(function(x){if(x.j&&x.j.ok){alert('تم دفع الجلسة. ارجع إلى البرنامج واضغط «جلب الآن».');}"
            + "else{alert('لم تُقبل الجلسة: '+((x.j&&x.j.error)||('حالة '+x.s)));}})"
            + ".catch(function(e){alert('تعذّر الوصول إلى البرنامج: '+e.message);});})();";
        return "javascript:" + js;
    }

    private PetroAppImportService ImportService()
        => new(_db, _clock, _audit, new FuelFillService(_db, _clock, _audit, new AccountingService(_db, _clock, _audit, _settings)), _settings);

    /// <summary>
    /// «اربط بحافلة» من جدول التعبئات (أمر المالك ٢٩ ديسمبر): نفس مسار LinkFill لكنه يعيد إلى الشاشة
    /// برسالة عربية بدل JSON — الزر في الجدول للمالك وحده.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkFillBus(string? invoice, string? busNumber, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var inv = (invoice ?? string.Empty).Trim();
        var bn = (busNumber ?? string.Empty).Trim();
        if (inv.Length == 0 || bn.Length == 0)
        {
            TempData["Error"] = "اختر حافلة أولًا.";
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) { TempData["Error"] = "لا تعبئة بهذا الرقم."; return RedirectToAction(nameof(Index), new { tab = "fills" }); }
        if (fill.FuelLogId is not null) { TempData["Error"] = "التعبئة مرحَّلة بقيد بالفعل — لا تُعاد."; return RedirectToAction(nameof(Index), new { tab = "fills" }); }
        var bus = await _db.Buses.FirstOrDefaultAsync(b => b.Number == bn && b.IsActive, ct);
        if (bus is null) { TempData["Error"] = "لا حافلة نشطة بهذا الرقم."; return RedirectToAction(nameof(Index), new { tab = "fills" }); }

        // إن كانت موسومة «غير منسوبة»: يُعكس قيدها أولًا (لا يُعدّل ولا يُحذف) ثم تُرحَّل على الحافلة المختارة.
        if (fill.ExcludedAtUtc is not null)
        {
            var back = await ImportService().UnexcludeAsync(actor, inv, ct);
            if (!back.Succeeded) { TempData["Error"] = back.Error; return RedirectToAction(nameof(Index), new { tab = "fills" }); }
        }

        fill.BusId = bus.Id;
        fill.OfficeId = bus.OfficeId;
        _audit.Log(actor, "ربط تعبئة بتروآب بحافلة (يدوي)", "PetroAppFill", fill.Id.ToString(),
            $"فاتورة {fill.InvoiceNumber} — لوحة {fill.PlateNumber ?? "—"} => حافلة {bus.Number} ({bus.PlateNumber}) — {fill.Litres} لتر — {Fmt.Money(fill.Cost)}");
        await _db.SaveChangesAsync(ct);
        var posted = await ImportService().PostPendingAsync(actor, ct);
        TempData["Success"] = $"رُبطت الفاتورة {fill.InvoiceNumber} بالحافلة {bus.Number} ({bus.PlateNumber})" +
            (posted.Succeeded ? $" ورُحّل قيدها." : $" — لكن الترحيل لم يتم: {posted.Error}");
        return RedirectToAction(nameof(Index), new { tab = "fills" });
    }

    /// <summary>
    /// استبعاد تعبئة («ليست تبع كود باص») — أمر المالك ٢٩ ديسمبر: تُعلَّم ولا تُحذف، وتخرج من العدّاد
    /// ومن حساب الوقود والتقارير. التراجع متاح.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExcludeFill(string? invoice, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var r = await ImportService().ExcludeAsync(actor, invoice, reason, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"وُسمت التعبئة {r.Value!.InvoiceNumber} ({Fmt.Money(r.Value.Cost)}) «غير منسوبة» — المال باقٍ مصروفًا في دفاتر الشركة، وخارج تكلفة أي حافلة."
            : r.Error;
        return RedirectToAction(nameof(Index), new { tab = "fills" });
    }

    /// <summary>تراجع عن استبعاد تعبئة — تعود «غير مربوطة» حتى تُربط بحافلة.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnexcludeFill(string? invoice, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Trainer)) return Forbid();
        var r = await ImportService().UnexcludeAsync(actor, invoice, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? $"أُلغي استبعاد التعبئة {r.Value!.InvoiceNumber} — عادت غير مربوطة."
            : r.Error;
        return RedirectToAction(nameof(Index), new { tab = "fills" });
    }

    private PetroFillTimeFixService TimeFixService()
    {
        var accounting = new AccountingService(_db, _clock, _audit, _settings);
        return new PetroFillTimeFixService(_db, _clock, _audit, accounting, new FuelFillService(_db, _clock, _audit, accounting));
    }

    /// <summary>
    /// تصحيح وقت تعبئة مستوردة (أمر المالك ٢٩ ديسمبر بكلمة «توكل على الله»): الوقت وحده — لا مبلغ ولا لوحة ولا حذف.
    /// وإن تغيّر اليوم: قيد عكسي بتاريخ التصحيح ثم إعادة ترحيل على التاريخ الصحيح، وسطر تدقيق.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FixFillTime(string? invoice, string? date, string? time, string? reason, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer)) return Forbid();
        if (!DateTime.TryParseExact(((date ?? "") + " " + (time ?? "")).Trim(), "yyyy-MM-dd HH:mm",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var local))
        {
            TempData["Error"] = "التاريخ أو الوقت غير صحيح — الصيغة yyyy-MM-dd و HH:mm.";
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        var result = await TimeFixService().FixAsync(actor, invoice, local, reason, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        var v = result.Value!;
        TempData["Success"] = $"صُحّح وقت الفاتورة {v.Invoice}: {v.OldCairo} ← {v.NewCairo}" +
            (v.DayChanged ? $" — تغيّر اليوم، عكسي {v.ReversalRef} وجديد {v.NewEntryRef}" : " — الوقت وحده، بلا أثر محاسبي") +
            $" — الميزان مدين {Fmt.Money(v.Debit)} / دائن {Fmt.Money(v.Credit)} ({(v.Balanced ? "متوازن" : "غير متوازن")}).";
        return RedirectToAction(nameof(Index), new { tab = "fills" });
    }

    [RequireCapability(Capability.ViewTreasury)]
    public async Task<IActionResult> Link(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var state = await new PetroAppStateService(_db, _clock).GetAsync(ct);
        var batches = await _db.PetroAppBatches.AsNoTracking().OrderByDescending(b => b.Id).Take(10).ToListAsync(ct);
        var fills = await _db.PetroAppFills.AsNoTracking().OrderByDescending(f => f.Id).Take(20).ToListAsync(ct);
        var unmapped = await _db.PetroAppFills.AsNoTracking().CountAsync(f => f.BusId == null && f.ExcludedAtUtc == null, ct);
        var (user, pass, apiKey, cookies) = await _creds.GetAsync(ct);
        ViewData["State"] = state;
        ViewData["Batches"] = batches;
        ViewData["Fills"] = fills;
        ViewData["Unmapped"] = unmapped;
        ViewData["IsOwner"] = actor.Role == Role.Owner;
        ViewData["MaskedUser"] = PetroAppCredentials.Mask(user);
        ViewData["MaskedPass"] = string.IsNullOrWhiteSpace(pass) ? "— لم يُضبط —" : "••••••••";
        ViewData["HasApiKey"] = !string.IsNullOrWhiteSpace(apiKey);
        ViewData["SessionPathEnabled"] = await SessionPathEnabledAsync(ct);
        // أداة دفع الجلسة (أمر المالك ٢٨ ديسمبر): زر مفضلة يقرأ رمز الجلسة من البوابة ويرسله لبرنامجنا بمفتاح الدفع.
        // تُبنى للمالك وحده، ولا يُكتب رمز الجلسة في أي صفحة — الرمز يُقرأ لحظة الضغط من متصفحه.
        ViewData["PushBookmarklet"] = actor.Role == Role.Owner && !string.IsNullOrWhiteSpace(apiKey)
            ? BuildPushBookmarklet(apiKey!)
            : null;
        ViewData["HasCookies"] = !string.IsNullOrWhiteSpace(cookies);
        ViewData["Standard"] = await ImportService().StandardPer100Async(ct);
        ViewData["Tolerance"] = await ImportService().TolerancePercentAsync(ct);
        ViewData["Consumption"] = await ImportService().ConsumptionAsync(_clock.UtcNow.AddDays(-30), _clock.UtcNow.AddDays(1), ct);
        ViewData["Buses"] = await _db.Buses.AsNoTracking().Where(b => b.IsActive)
            .OrderBy(b => b.Number).ToListAsync(ct);
        return View("Link");
    }

    /// <summary>حفظ بيانات الدخول — المالك وحده، ومشفَّرة، ولا تُعاد في أي شاشة.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCredentials(string? userName, string? password, string? apiKey, string? cookies, decimal? standard, decimal? tolerance, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "بيانات دخول بتروآب يضبطها المالك وحده.";
            return RedirectToAction(nameof(Link));
        }
        await _creds.SaveAsync(userName, password, apiKey, cookies, ct);
        if (standard is > 0m) await _settings.SetAsync(PetroAppImportService.StandardKey, standard.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), ct);
        if (tolerance is >= 0m) await _settings.SetAsync(PetroAppImportService.ToleranceKey, tolerance.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), ct);
        _audit.Log(actor, "ضبط ربط بتروآب", "Settings", "petroapp",
            "حُفظت بيانات الدخول مشفَّرة" + (string.IsNullOrWhiteSpace(userName) ? "" : " (اسم المستخدم مذكور)") +
            (string.IsNullOrWhiteSpace(apiKey) ? "" : " · مفتاح الدفع مضبوط") +
            (standard is > 0m ? $" · الاستهلاك القياسي {standard:0.##} لتر/١٠٠كم" : "") +
            (tolerance is >= 0m ? $" · السماح {tolerance:0.##}%" : ""));
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = "حُفظ ربط بتروآب — البيانات مشفَّرة ولا تظهر في أي شاشة بعد الحفظ.";
        return RedirectToAction(nameof(Link));
    }

    /// <summary>«جلب الآن» — للمالك والمدير، يرفع التوقف ويحاول جلب فواتير اليوم.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FetchNow(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "«جلب الآن» للمالك وحده.";
            return RedirectToAction(nameof(Link));
        }
        var states = new PetroAppStateService(_db, _clock);
        await states.ResumeAsync(ct);
        var session = await _creds.GetSessionAsync(ct);
        if (!session.Ready)
        {
            await states.MarkErrorAsync("انتهت جلسة بتروآب — تنتظر تجديد الصباح.", true, ct);
            TempData["Error"] = "لا جلسة محفوظة للبوابة. الدخول البرمجي بالكلمة غير ممكن (البوابة تشترط reCAPTCHA عند الخادم)، والجلسة تُدفع من المسار الإداري بمفتاح الدفع.";
            return RedirectToAction(nameof(Link));
        }
        var today = Fmt.ToCairo(_clock.UtcNow).Date;
        var fetched = await _fetcher.FetchAsync(session.Token, session.Fingerprint, session.Cookies, today, ct);
        if (!fetched.Ok)
        {
            if (fetched.NeedsSession) await _creds.ClearSessionAsync(ct);   // لا يبقى رمز منتهٍ في القاعدة
            await states.MarkErrorAsync(fetched.Error ?? "فشل الجلب", fetched.NeedsSession, ct);
            TempData["Error"] = fetched.Error;
            return RedirectToAction(nameof(Link));
        }
        var rows = PetroAppFetcher.ParseJson(fetched.Html);
        if (rows.Count == 0) rows = PetroAppFetcher.ParseRows(fetched.Html);
        if (rows.Count == 0)
        {
            await states.MarkErrorAsync("ردّت البوابة 200 لكن لم أقرأ صفوفًا — راجع شكل الرد أو وجود فواتير اليوم.", false, ct);
            TempData["Error"] = "ردّت البوابة (200) لكن لم أقرأ صفوفًا. لم أستورد شيئًا.";
            return RedirectToAction(nameof(Link));
        }
        var dtos = rows.Select(r => new PetroAppImportService.FillDto(
            r.Invoice, null, r.Plate, null, null, "سولار", 0m, r.Litres, r.Cost, null, r.Per100, r.ServiceFee, null, r.OdoImage, r.At)).ToList();
        var result = await ImportService().ImportAsync(actor, dtos, null, ct);
        if (!result.Succeeded)
        {
            await states.MarkErrorAsync(result.Error, false, ct);
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Link));
        }
        await states.MarkSuccessAsync(result.Value!.Read, result.Value.New, result.Value.Duplicate, ct);
        TempData["Success"] = $"جُلب اليوم: قرأ {result.Value.Read} سطرًا · جديد {result.Value.New} · مكرر {result.Value.Duplicate}" +
            (result.Value.Unmapped > 0 ? $" · بلا ربط {result.Value.Unmapped} ({string.Join(" · ", result.Value.UnmappedPlates)})" : "") + ".";
        return RedirectToAction(nameof(Link));
    }

    /// <summary>
    /// نقطة الدفع: يقبل قائمة تعبئات JSON مع مفتاح في الترويسة X-Api-Key.
    /// تُستخدم من الجالب الداخلي أو من منبّه خارجي مجاني كل ١٥ دقيقة.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Import(CancellationToken ct)
    {
        var (_, _, apiKey, _) = await _creds.GetAsync(ct);
        if (string.IsNullOrWhiteSpace(apiKey))
            return StatusCode(503, new { error = "مفتاح الدفع غير مضبوط. اضبطه من شاشة ربط بتروآب." });
        var given = Request.Headers["X-Api-Key"].ToString();
        if (!string.Equals(given, apiKey, StringComparison.Ordinal))
            return Unauthorized(new { error = "مفتاح غير صحيح." });

        List<PetroAppImportService.FillDto>? fills;
        try
        {
            using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement : doc.RootElement.GetProperty("fills");
            fills = arr.EnumerateArray().Select(e => new PetroAppImportService.FillDto(
                e.GetProperty("invoiceNumber").GetString() ?? "",
                e.TryGetProperty("branch", out var br) ? br.GetString() : null,
                e.TryGetProperty("plateNumber", out var pl) ? pl.GetString() : null,
                e.TryGetProperty("internalNumber", out var inum) ? inum.GetString() : null,
                e.TryGetProperty("tripNumber", out var tr) ? tr.GetString() : null,
                e.TryGetProperty("fuelType", out var ft) ? ft.GetString() : null,
                e.TryGetProperty("pricePerLitre", out var ppl) ? ppl.GetDecimal() : 0m,
                e.GetProperty("litres").GetDecimal(),
                e.GetProperty("cost").GetDecimal(),
                e.TryGetProperty("kmPerLitre", out var kpl) ? kpl.GetDecimal() : null,
                e.TryGetProperty("consumptionPer100", out var cp) ? cp.GetDecimal() : null,
                e.TryGetProperty("serviceFee", out var sf) ? sf.GetDecimal() : 0m,
                e.TryGetProperty("driverName", out var dn) ? dn.GetString() : null,
                e.TryGetProperty("meterImageUrl", out var mi) ? mi.GetString() : null,
                e.TryGetProperty("at", out var at) && at.TryGetDateTime(out var dt) ? dt : _clock.UtcNow
            )).ToList();
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = "صيغة الدفعة غير صحيحة: " + ex.Message });
        }

        var owner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Role == Role.Owner, ct);
        if (owner is null) return StatusCode(500, new { error = "لا يوجد مالك في القاعدة." });
        var actor = new Actor(owner.Id, "petroapp-importer", Role.Owner, "نقطة الدفع");
        var result = await ImportService().ImportAsync(actor, fills, null, ct);
        if (!result.Succeeded)
        {
            await new PetroAppStateService(_db, _clock).MarkErrorAsync(result.Error, false, ct);
            return BadRequest(new { error = result.Error });
        }
        await new PetroAppStateService(_db, _clock).MarkSuccessAsync(result.Value!.Read, result.Value.New, result.Value.Duplicate, ct);
        return Ok(new { batch = result.Value.BatchKey, result.Value.Read, result.Value.New, result.Value.Duplicate, result.Value.Unmapped, unmappedPlates = result.Value.UnmappedPlates });
    }

    /// <summary>
    /// نقطة استيراد بتروآب المحمية برمز: يستقبل ملف التعبئات (JSON) من أي جامع خارجي مجاني.
    /// بلا رمز صحيح ⇒ 401 ولا يُقرأ الملف. كل استيراد يُسجَّل في سطر تدقيق واحد.
    /// «الترحيل التلقائي بعد الاستيراد» مطفأ افتراضيًا، ولا يعمل إلا إن فتحه المالك من الإعدادات.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> ImportToken(CancellationToken ct)
    {
        var session = await _creds.GetSessionAsync(ct);
        if (string.IsNullOrWhiteSpace(session.ApiKey))
            return StatusCode(503, new { error = "رمز الاستيراد غير مضبوط." });
        var given = Request.Headers["X-Api-Key"].ToString();
        if (string.IsNullOrWhiteSpace(given) || !string.Equals(given, session.ApiKey, StringComparison.Ordinal))
            return Unauthorized(new { error = "رمز الاستيراد غير صحيح." });

        string json;
        using (var reader = new StreamReader(Request.Body, System.Text.Encoding.UTF8))
            json = await reader.ReadToEndAsync(ct);
        var parsed = PetroAppFileImport.Parse(json, _clock.UtcNow);
        if (parsed.Fills.Count == 0)
            return BadRequest(new { error = "لم أقرأ أي صف صالح.", rejected = parsed.Rejected });

        var owner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Role == Role.Owner, ct);
        if (owner is null) return StatusCode(500, new { error = "لا يوجد مالك في القاعدة." });
        var actor = new Actor(owner.Id, "petroapp-token-import", Role.Owner, "استيراد برمز");

        var result = await ImportService().ImportAsync(actor, parsed.Fills, null, ct);
        if (!result.Succeeded)
        {
            await new PetroAppStateService(_db, _clock).MarkErrorAsync(result.Error, false, ct);
            return BadRequest(new { error = result.Error });
        }
        var v = result.Value!;
        await new PetroAppStateService(_db, _clock).MarkSuccessAsync(v.Read, v.New, v.Duplicate, ct);

        var autoPost = string.Equals(await _settings.GetAsync("petroapp.autoPost", "0", ct), "1", StringComparison.Ordinal);
        int posted = 0, mapped = 0;
        if (autoPost)
        {
            var post = await ImportService().PostPendingAsync(actor, ct);
            if (post.Succeeded) { posted = post.Value!.Posted; mapped = post.Value.Mapped; }
        }

        _audit.Log(actor, "استيراد تعبئات بتروآب برمز", "PetroAppBatch", v.BatchKey,
            $"قرأ {v.Read} · جديد {v.New} · مكرر {v.Duplicate} · مرفوض {parsed.Rejected.Count}" +
            (autoPost ? $" · ترحيل تلقائي: ربط {mapped} ورُحّل {posted}" : " · الترحيل التلقائي مغلق"));
        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            batch = v.BatchKey, read = v.Read, added = v.New, duplicate = v.Duplicate,
            rejected = parsed.Rejected.Count, unmapped = v.Unmapped, unmappedPlates = v.UnmappedPlates,
            autoPost, posted, mapped
        });
    }

    /// <summary>فتح/إغلاق «الترحيل التلقائي بعد الاستيراد» — المالك وحده.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetAutoPost(bool enabled, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "إعداد الترحيل التلقائي للمالك وحده.";
            return RedirectToAction(nameof(Index), new { tab = "link" });
        }
        await _settings.SetAsync("petroapp.autoPost", enabled ? "1" : "0", ct);
        _audit.Log(actor, enabled ? "فتح الترحيل التلقائي لتعبئات بتروآب" : "إغلاق الترحيل التلقائي لتعبئات بتروآب",
            "Settings", "petroapp.autoPost", enabled ? "مفتوح" : "مغلق");
        await _db.SaveChangesAsync(ct);
        TempData["Success"] = enabled ? "الترحيل التلقائي بعد الاستيراد مفتوح." : "الترحيل التلقائي بعد الاستيراد مغلق.";
        return RedirectToAction(nameof(Index), new { tab = "link" });
    }

    /// <summary>
    /// «ترحيل المتأخرة»: يعيد ربط اللوحات بالحافلات ثم يُرحّل كل صف مسجّل بلا قيد.
    /// لا يمسّ صفًّا له قيد، ولا يخترع مركز تكلفة: ما بقي بلا حافلة يبقى موسومًا ويُعدّ في الرد.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostPending(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["Error"] = "ترحيل المتأخرة للمالك وحده.";
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        var result = await ImportService().PostPendingAsync(actor, ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        var v = result.Value!;
        var msg = $"ربط {v.Mapped} لوحة · رُحّل {v.Posted} تعبئة بقيد متوازن";
        if (v.Failed > 0) msg += $" · فشل {v.Failed}";
        if (v.StillUnmappedPlates.Count > 0)
            msg += $" · بقي بلا حافلة {v.StillUnmappedPlates.Count} ({string.Join(" · ", v.StillUnmappedPlates)}) — اربط اللوحة بحافلة ثم أعد الترحيل";
        TempData["Success"] = msg + ".";
        return RedirectToAction(nameof(Index), new { tab = "fills" });
    }

    /// <summary>
    /// استيراد ملف تعبئات (JSON) من داخل البرنامج — للمالك وحده.
    /// البيانات وحدها تنتقل بلا أي اعتماد: منع التكرار برقم الفاتورة · قيد متوازن لكل تعبئة ·
    /// ربط اللوحة بمركز تكلفة الحافلة · واللوحة المجهولة تُسجَّل موسومة «لوحة غير مربوطة».
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportFile(IFormFile? file, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.PetroAppImport))
        {
            TempData["Error"] = "استيراد ملف التعبئات للمالك أو حساب الاستيراد.";
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        if (file is null || file.Length == 0)
        {
            TempData["Error"] = "لم يُرفع ملف.";
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }
        if (file.Length > 5 * 1024 * 1024)
        {
            TempData["Error"] = "الملف أكبر من ٥ ميجابايت.";
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }

        string json;
        using (var reader = new StreamReader(file.OpenReadStream(), System.Text.Encoding.UTF8))
            json = await reader.ReadToEndAsync(ct);

        var parsed = PetroAppFileImport.Parse(json, _clock.UtcNow);
        if (parsed.Fills.Count == 0)
        {
            TempData["Error"] = "لم أقرأ أي صف صالح. " + string.Join(" · ", parsed.Rejected.Take(5));
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }

        var result = await ImportService().ImportAsync(actor, parsed.Fills, null, ct);
        if (!result.Succeeded)
        {
            await new PetroAppStateService(_db, _clock).MarkErrorAsync(result.Error, false, ct);
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index), new { tab = "fills" });
        }

        var v = result.Value!;
        var msg = $"قرأ {v.Read} · جديد {v.New} · مكرر {v.Duplicate} · مرفوض {parsed.Rejected.Count}";
        if (v.Unmapped > 0)
            msg += $" · لوحة غير مربوطة {v.Unmapped} ({string.Join(" · ", v.UnmappedPlates)}) — سُجّلت وتبقى حتى تربطها بحافلة";
        if (parsed.Rejected.Count > 0)
            msg += ". أسباب الرفض: " + string.Join(" · ", parsed.Rejected.Take(5));
        await new PetroAppStateService(_db, _clock).MarkSuccessAsync(v.Read, v.New, v.Duplicate, ct);
        TempData["Success"] = msg + ".";
        return RedirectToAction(nameof(Index), new { tab = "fills" });
    }

    /// <summary>
    /// دفع جلسة البوابة. **الرمز نفسه هو إثبات الهوية**: لا مفتاح ولا سرّ يُنقل.
    /// يُقبل الرمز فقط إذا أثبت نفسه أمام بتروآب (طلب واحد على فواتير اليوم ⇒ 200)، ويُرفض بلا تخزين عند 401.
    /// حدّ ٢٠ محاولة في الساعة لكل مصدر. الرد لا يحمل أي سر: {ok, sessionValid, expiresAtGuess}.
    /// مفتاح X-Api-Key يبقى طريق طوارئ فقط (إن أُرسل صحيحًا يُقبل بلا فحص شبكي).
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [IgnoreAntiforgeryToken]
    [Microsoft.AspNetCore.Cors.EnableCors("petroapp-push")]
    public async Task<IActionResult> PushSession(CancellationToken ct)
    {
        // HTTPS فقط (أمر المالك ٢٨ ديسمبر): لا يُقبل رمز جلسة على اتصال غير مشفّر.
        var proto = Request.Headers["X-Forwarded-Proto"].ToString();
        if (!Request.IsHttps && !string.Equals(proto, "https", StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, new { ok = false, error = "الاتصال يجب أن يكون HTTPS." });
        if (!await SessionPathEnabledAsync(ct))
            return StatusCode(503, new { ok = false, error = "مسار الجلسة معطّل — الاستيراد يتم من ملف JSON." });
        string? token = null, fingerprint = null, cookies = null;
        try
        {
            using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
            var r = doc.RootElement;
            token = r.TryGetProperty("token", out var t) ? t.GetString() : null;
            fingerprint = r.TryGetProperty("fingerprint", out var f) ? f.GetString() : null;
            cookies = r.TryGetProperty("cookies", out var c) ? c.GetString() : null;
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = "صيغة الطلب غير صحيحة: " + ex.Message });
        }
        if (string.IsNullOrWhiteSpace(token) && string.IsNullOrWhiteSpace(cookies))
            return BadRequest(new { error = "أرسل token (أو cookies في الطوارئ)." });

        var source = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var nowUtc = _clock.UtcNow;
        if (!_limiter.Allow(source, nowUtc))
            return StatusCode(429, new { ok = false, error = "تجاوزت ٢٠ محاولة في الساعة من هذا المصدر." });

        var session = await _creds.GetSessionAsync(ct);
        var emergencyKey = Request.Headers["X-Api-Key"].ToString();
        var keyOk = !string.IsNullOrWhiteSpace(session.ApiKey) && string.Equals(emergencyKey, session.ApiKey, StringComparison.Ordinal);

        if (!keyOk)
        {
            if (string.IsNullOrWhiteSpace(token))
                return Unauthorized(new { ok = false, sessionValid = false, error = "لا رمز للتحقق منه." });

            var today = Fmt.ToCairo(nowUtc).Date;
            var probe = await _fetcher.FetchAsync(token, fingerprint, cookies, today, ct);
            if (!probe.Ok)
            {
                // محاولة مرفوضة: تُسجَّل بلا حفظ الرمز ولا أي جزء منه.
                _audit.Log(new Actor(0, "petroapp-session", Role.Owner, "دفع جلسة بتروآب"),
                    "رفض دفع جلسة بتروآب", "PetroAppState", null,
                    $"الرمز لم يُثبت نفسه (حالة {probe.Status}) — لم يُخزَّن شيء.");
                await _db.SaveChangesAsync(ct);
                if (probe.NeedsSession)
                    return Unauthorized(new { ok = false, sessionValid = false, error = "البوابة رفضت الرمز (401) — لم يُخزَّن." });
                return StatusCode(502, new { ok = false, sessionValid = false, error = "تعذّر التحقق من الرمز الآن: " + probe.Error });
            }
        }

        await _creds.SaveSessionAsync(token, fingerprint, cookies, ct);
        var after = await _creds.GetSessionAsync(ct);
        _audit.Log(new Actor(0, "petroapp-session", Role.Owner, "دفع جلسة بتروآب"),
            "دفع جلسة بتروآب", "PetroAppState", null,
            $"طريق {(keyOk ? "المفتاح (طوارئ)" : "إثبات الرمز")} · token={after.HasToken} · fingerprint={after.HasFingerprint}");
        await _db.SaveChangesAsync(ct);
        _kick.Kick();
        return Ok(new
        {
            ok = true, sessionValid = after.HasToken,
            expiresAtGuess = nowUtc.AddHours(23),
            hasFingerprint = after.HasFingerprint
        });
    }

    /// <summary>
    /// ربط الجلسة برابط عادي (GET) لمن لا يستطيع POST: /Petroapp/Session/{code}?t=..&f=..
    /// الرمز لمرة واحدة ويتغيّر كل ساعة ويُعرض للمالك وحده. يُقبل الرمز فقط إذا أثبت نفسه أمام البوابة (200).
    /// لا يُسجَّل أي سرّ: سطر واحد «محاولة ربط: نجحت/فشلت» بلا قيم.
    /// </summary>
    [AllowAnonymous]
    [HttpGet]
    [IgnoreAntiforgeryToken]
    [Route("Petroapp/Session/{code}")]   // المسار الافتراضي يربط المقطع بـ id فقط، فالرمز يحتاج مسارًا صريحًا
    public async Task<IActionResult> Session(string code, string? t, string? f, string? cookies, CancellationToken ct)
    {
        if (!await SessionPathEnabledAsync(ct))
            return new ContentResult { StatusCode = 503, ContentType = "text/html; charset=utf-8",
                Content = "<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>مسار الجلسة معطّل</title></head><body style=\"font-family:system-ui;padding:40px;text-align:center\"><h1>مسار الجلسة معطّل</h1><p>الاستيراد يتم من ملف JSON داخل البرنامج.</p></body></html>" };
        var source = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var nowUtc = _clock.UtcNow;

        IActionResult Page(string title, string message, int status)
        {
            var html = "<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\">"
                + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>" + title + "</title>"
                + "<style>body{font-family:system-ui,Segoe UI,Tahoma,sans-serif;background:#0b1f3a;color:#fff;display:grid;place-items:center;height:100vh;margin:0}"
                + ".c{background:#fff;color:#0b1f3a;padding:26px 30px;border-radius:14px;text-align:center;max-width:420px}"
                + "h1{font-size:20px;margin:0 0 8px}p{color:#475569;margin:0;line-height:1.7}</style></head><body><div class=\"c\">"
                + "<h1>" + title + "</h1><p>" + message + "</p></div></body></html>";
            return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = status };
        }

        if (!_limiter.Allow(source, nowUtc))
            return Page("محاولات كثيرة", "تجاوزت ٢٠ محاولة في الساعة. أعد المحاولة لاحقًا.", 429);

        var codeOk = await _linkCode.TryConsumeAsync(code, ct);
        if (!codeOk)
        {
            _audit.Log(new Actor(0, "petroapp-session", Role.Owner, "ربط جلسة بتروآب"), "محاولة ربط: فشلت", "PetroAppState", null, "رمز الربط غير صالح أو مستعمل أو منتهٍ.");
            await _db.SaveChangesAsync(ct);
            return Page("الرمز غير صالح", "رمز الربط غير صالح أو استُعمل من قبل أو انتهت ساعته. اطلب رمزًا جديدًا من صفحة بتروآب.", 401);
        }
        if (string.IsNullOrWhiteSpace(t))
        {
            _audit.Log(new Actor(0, "petroapp-session", Role.Owner, "ربط جلسة بتروآب"), "محاولة ربط: فشلت", "PetroAppState", null, "لا رمز جلسة في الرابط.");
            await _db.SaveChangesAsync(ct);
            return Page("لا رمز جلسة", "الرابط لا يحمل رمز جلسة. أعد نسخه من الأداة.", 400);
        }

        var probe = await _fetcher.FetchAsync(t, f, cookies, Fmt.ToCairo(nowUtc).Date, ct);
        if (!probe.Ok)
        {
            _audit.Log(new Actor(0, "petroapp-session", Role.Owner, "ربط جلسة بتروآب"), "محاولة ربط: فشلت", "PetroAppState", null,
                $"الرمز لم يُثبت نفسه أمام البوابة (حالة {probe.Status}) — لم يُخزَّن شيء.");
            await _db.SaveChangesAsync(ct);
            return probe.NeedsSession
                ? Page("الرمز غير صالح", "البوابة رفضت رمز الجلسة (401) — لم يُخزَّن شيء.", 401)
                : Page("تعذّر التحقق", "تعذّر الوصول إلى البوابة الآن — لم يُخزَّن شيء. أعد المحاولة.", 502);
        }

        await _creds.SaveSessionAsync(t, f, cookies, ct);
        _audit.Log(new Actor(0, "petroapp-session", Role.Owner, "ربط جلسة بتروآب"), "محاولة ربط: نجحت", "PetroAppState", null, "خُزِّنت الجلسة مشفَّرة.");
        await _db.SaveChangesAsync(ct);
        _kick.Kick();
        return Page("تم ربط الجلسة", "تم ربط جلسة بتروآب بنجاح. سيبدأ الجلب التلقائي من نفسه.", 200);
    }

    /// <summary>حالة الجلسة فقط — بلا أي سرّ. للمشرف بمفتاح الدفع.</summary>
    [AllowAnonymous]
    [HttpGet]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> SessionStatus(CancellationToken ct)
    {
        var session = await _creds.GetSessionAsync(ct);
        if (string.IsNullOrWhiteSpace(session.ApiKey))
            return StatusCode(503, new { error = "مفتاح الدفع غير مضبوط." });
        if (!string.Equals(Request.Headers["X-Api-Key"].ToString(), session.ApiKey, StringComparison.Ordinal))
            return Unauthorized(new { error = "مفتاح غير صحيح." });
        var state = await new PetroAppStateService(_db, _clock).GetAsync(ct);
        return Ok(new
        {
            hasToken = session.HasToken, hasFingerprint = session.HasFingerprint, hasCookies = session.HasCookies,
            lastSuccessUtc = state?.LastSuccessUtc, lastError = state?.LastError, sessionOk = state?.SessionOk, halted = state?.Halted, haltedReason = state?.HaltedReason
        });
    }

    /// <summary>
    /// آخر قراءات الرصيد كما سجّلها الجالب (أمر المالك ٣٠ ديسمبر): الحقول المقروءة فقط،
    /// بلا نص الرد الخام وبلا أي بيانات اعتماد. للعرض والتشخيص، ولا يكتب شيئًا.
    /// </summary>
    public async Task<IActionResult> BalancesJson(CancellationToken ct)
    {
        try
        {
            var rows = await _db.PetroAppBalances.AsNoTracking()
                .OrderByDescending(x => x.Id).Take(8)
                .Select(x => new { x.Id, AtUtc = x.AtUtc, Main = x.MainBalance, Total = x.TotalBalance, Source = x.TotalSource,
                    Sub = x.SubscriptionName, Ok = x.Ok, Error = x.ErrorCode })
                .ToListAsync(ct);
            return Json(new { count = rows.Count, rows });
        }
        catch (Exception ex)
        {
            return Json(new { count = 0, error = ex.GetType().Name + ": " + ex.Message, inner = ex.InnerException?.Message });
        }
    }

    /// <summary>قراءة الآن (أو إعادة آخر قراءة إن كانت أحدث من ٣٠ ثانية) — نافذة منع تكرار على السيرفر.</summary>
    private async Task<(bool Ok, string? Error)> ReadBalanceNowAsync(bool force, CancellationToken ct)
    {
        var last = await _db.PetroAppBalances.AsNoTracking().OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (!force && last is not null && (_clock.UtcNow - last.AtUtc).TotalSeconds < 30)
            return (last.Ok, last.ErrorCode);
        var session = await _creds.GetSessionAsync(ct);
        if (!session.Ready) return (false, "no_session");
        var bal = await _fetcher.BalancesAsync(session.Token, session.Fingerprint, session.Cookies, ct);
        _db.PetroAppBalances.Add(new CodeBus.Core.Domain.PetroAppBalance
        {
            AtUtc = _clock.UtcNow, MainBalance = bal.MainBalance, TotalBalance = bal.TotalBalance,
            TotalSource = bal.TotalSource, SubscriptionName = bal.SubscriptionName,
            SubscriptionExpiry = bal.SubscriptionExpiry is null ? null : DateTime.SpecifyKind(bal.SubscriptionExpiry.Value, DateTimeKind.Utc),
            RawJson = bal.RawJson, Ok = bal.Ok,
            ErrorCode = bal.NeedsSession ? "session_expired" : (bal.Ok ? null : (bal.Error ?? "unknown"))
        });
        await _db.SaveChangesAsync(ct);
        return (bal.Ok, bal.Error ?? (bal.NeedsSession ? "session_expired" : null));
    }

    /// <summary>صفحة عدّاد بتروآب (أمر المالك ٣٠ ديسمبر): الرصيدان بارزين، والحركة، وآخر تحديث.</summary>
    public async Task<IActionResult> Balances(CancellationToken ct)
    {
        await ReadBalanceNowAsync(false, ct);
        return View();
    }

    /// <summary>بيانات العدّاد للتحديث التلقائي كل ٣٠ ثانية (لا يرفع تردد الجالب الخلفي).</summary>
    public async Task<IActionResult> BalancesLive(bool force, CancellationToken ct)
    {
        var (ok, err) = await ReadBalanceNowAsync(force, ct);
        var svc = new PetroAppBalanceService(_db, _clock);
        var snap = await svc.SnapshotAsync(ct);
        var prev = await svc.PreviousAsync(ct);
        var fill = await svc.LastFillAsync(ct);
        var th = await svc.ThresholdAsync(ct);
        decimal? dMain = null, dTotal = null;
        if (prev is not null && snap.HasReading)
        {
            if (snap.Main is decimal cm && prev.Main is decimal pm) dMain = cm - pm;
            if (snap.Total is decimal ct2 && prev.Total is decimal pt) dTotal = ct2 - pt;
        }
        return Json(new
        {
            ok = snap.HasReading && ok,
            error = err,
            hasReading = snap.HasReading,
            main = snap.Main,
            total = snap.Total,
            atUtc = snap.AtUtc is null ? null : DateTime.SpecifyKind(snap.AtUtc.Value, DateTimeKind.Utc).ToString("o"),
            secondsAgo = snap.AtUtc is null ? (int?)null : (int)Math.Max(0, (_clock.UtcNow - snap.AtUtc.Value).TotalSeconds),
            stale = snap.Stale,
            deltaMain = dMain,
            deltaTotal = dTotal,
            threshold = th,
            lowTotal = snap.Total is decimal t && t <= th,
            lastFill = fill.AtUtc is null ? null : new { busId = fill.BusId, litres = fill.Litres, cost = fill.Cost, atUtc = DateTime.SpecifyKind(fill.AtUtc.Value, DateTimeKind.Utc).ToString("o") }
        });
    }
}
