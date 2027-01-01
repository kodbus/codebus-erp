using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// استيراد تعبئات بتروآب: منع تكرار برقم الفاتورة، ربط اللوحة بحافلة، قيد مصروف متوازن لكل تفويلة،
/// وحساب لتر/١٠٠كم ومقارنته بالاستهلاك القياسي مع تنبيه عند التجاوز.
/// </summary>
public sealed class PetroAppImportService
{
    /// <summary>الاستهلاك القياسي الافتراضي عند بتروآب (لتر/١٠٠ كم) — إعداد قابل للتغيير.</summary>
    public const decimal DefaultStandardPer100 = 37m;
    /// <summary>نسبة التجاوز المسموحة قبل التنبيه — إعداد، افتراضي ١٠٪.</summary>
    public const decimal DefaultTolerancePercent = 10m;
    public const string StandardKey = "petroapp.standardPer100";
    public const string ToleranceKey = "petroapp.tolerancePercent";

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly FuelFillService _fuel;
    private readonly SettingsService _settings;

    public PetroAppImportService(CodeBusDbContext db, IAppClock clock, AuditService audit, FuelFillService fuel, SettingsService settings)
    {
        _db = db; _clock = clock; _audit = audit; _fuel = fuel; _settings = settings;
    }

    public sealed record FillDto(string InvoiceNumber, string? Branch, string? PlateNumber, string? InternalNumber,
        string? TripNumber, string? FuelType, decimal PricePerLitre, decimal Litres, decimal Cost,
        decimal? KmPerLitre, decimal? ConsumptionPer100, decimal ServiceFee, string? DriverName,
        string? MeterImageUrl, DateTime AtUtc, decimal? OdometerKm = null);

    public sealed record BatchResult(string BatchKey, int Read, int New, int Duplicate, int Unmapped, IReadOnlyList<string> UnmappedPlates);

    /// <summary>
    /// هل النص لوحة حقيقية؟ (أمر main ٢٨ ديسمبر): البوابة ترسل مكان اللوحة نصوصًا مثل «There is no image»
    /// حين لا تجد صورة. أي نص بلا رقم واحد على الأقل ليس لوحة، ويُعامَل «لا لوحة» ولا يُخزَّن.
    /// </summary>
    public static bool PlateIsReal(string? plate)
        => NormalizePlate(plate).Any(char.IsDigit);

    /// <summary>اللوحة كما تُخزَّن: النص الحقيقي فقط، وإلا NULL.</summary>
    public static string? PlateOrNull(string? plate)
        => PlateIsReal(plate) ? (string.IsNullOrWhiteSpace(plate) ? null : plate!.Trim()) : null;

    /// <summary>تطبيع اللوحة للمقارنة: بلا مسافات ولا شُرَط، وحروف كبيرة.</summary>
    public static string NormalizePlate(string? plate)
    {
        // أرقام عربية-هندية (٠-٩) وفارسية (۰-۹) تُطبَّع إلى إنجليزية قبل المطابقة:
        // ملفات بتروآب تصل بأرقام عربية أحيانًا، وبدونها لا تُربط أي لوحة (أمر المالك ٢٨ ديسمبر).
        var sb = new System.Text.StringBuilder();
        foreach (var raw in plate ?? string.Empty)
        {
            var c = raw;
            if (c >= '٠' && c <= '٩') c = (char)('0' + (c - '٠'));
            else if (c >= '۰' && c <= '۹') c = (char)('0' + (c - '۰'));
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        }
        return sb.ToString().ToUpperInvariant();
    }

    /// <summary>
    /// وسم الاستهلاك كما يُعرض: لا يُكتب «داخل الحد» إلا بعد حساب فعلي (أمر main ٢٨ ديسمبر).
    /// لا قراءة عدّاد ⇒ «غير محسوب»، ولا ادّعاء بلا رقم.
    /// </summary>
    public static string ConsumptionStatus(decimal? consumptionPer100, decimal standardPer100, decimal tolerancePercent)
        => consumptionPer100 is not decimal c || c <= 0m
            ? "غير محسوب"
            : OverLimit(c, standardPer100, tolerancePercent) ? "تجاوز الحد" : "داخل الحد";

    /// <summary>هل تجاوز الاستهلاك الحد المسموح؟ (القياسي + نسبة).</summary>
    public static bool OverLimit(decimal? consumptionPer100, decimal standardPer100, decimal tolerancePercent)
        => consumptionPer100 is decimal c && standardPer100 > 0m && c > standardPer100 * (1m + tolerancePercent / 100m);

    public async Task<decimal> StandardPer100Async(CancellationToken ct = default)
        => MaintenancePolicy.ParseLimit((await _settings.GetAsync(StandardKey, DefaultStandardPer100.ToString("0.##"), ct)) ?? "") is var v && v > 0m ? v : DefaultStandardPer100;

    public async Task<decimal> TolerancePercentAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(ToleranceKey, DefaultTolerancePercent.ToString("0.##"), ct);
        return decimal.TryParse((raw ?? "").Trim(), out var v) && v >= 0m ? v : DefaultTolerancePercent;
    }

    /// <summary>يستورد دفعة تعبئات: يُنشئ سطرًا لكل فاتورة جديدة، ويتخطى المكرر، ويربط اللوحة بالحافلة.</summary>
    public async Task<OperationResult<BatchResult>> ImportAsync(Actor actor, IReadOnlyList<FillDto> fills, string? batchKey = null, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<BatchResult>.Fail("استيراد تعبئات بتروآب من صلاحية المالك أو المدير.", "forbidden");
        if (fills.Count == 0)
            return OperationResult<BatchResult>.Fail("لا سطور في الدفعة.", "empty");

        var key = string.IsNullOrWhiteSpace(batchKey) ? $"PB-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}" : batchKey!.Trim();
        var buses = await _db.Buses.AsNoTracking().ToListAsync(ct);
        var byPlate = PlateIndex(buses);

        var seen = await _db.PetroAppFills.AsNoTracking().Select(f => f.InvoiceNumber).ToListAsync(ct);
        var known = seen.ToHashSet(StringComparer.OrdinalIgnoreCase);

        int added = 0, dup = 0, unmapped = 0;
        var unmappedPlates = new List<string>();
        foreach (var d in fills)
        {
            var inv = (d.InvoiceNumber ?? string.Empty).Trim();
            if (inv.Length == 0) continue;
            if (!known.Add(inv)) { dup++; continue; }

            var bus = FindBus(byPlate, d.PlateNumber);

            var row = new PetroAppFill
            {
                InvoiceNumber = inv,
                Branch = d.Branch,
                // نص مكان الصورة («There is no image») ليس لوحة: يُخزَّن NULL ويظهر «بلا لوحة» بصدق.
                PlateNumber = PlateOrNull(d.PlateNumber),
                InternalNumber = d.InternalNumber,
                TripNumber = d.TripNumber,
                FuelType = d.FuelType,
                PricePerLitre = d.PricePerLitre,
                Litres = d.Litres,
                Cost = d.Cost,
                KmPerLitre = d.KmPerLitre,
                ConsumptionPer100 = d.ConsumptionPer100,
                ServiceFee = d.ServiceFee,
                DriverName = d.DriverName,
                MeterImageUrl = d.MeterImageUrl,
                OdometerKm = d.OdometerKm is decimal od && od > 0 ? (int)Math.Round(od) : (int?)null,
                AtUtc = d.AtUtc,
                BusId = bus?.Id,
                OfficeId = bus?.OfficeId,
                ImportedAtUtc = _clock.UtcNow,
                ImportedBy = actor.UserName,
                BatchId = key
            };
            // حساب لتر/١٠٠كم من قراءة العدّاد عند توفّرها: المسافة بين هذه التعبئة وسابقتها لنفس الحافلة.
            if (row.ConsumptionPer100 is null && row.OdometerKm is int odo && bus is not null)
            {
                var prev = await _db.PetroAppFills.AsNoTracking()
                    .Where(f => f.BusId == bus.Id && f.OdometerKm != null && f.OdometerKm < odo && f.AtUtc < row.AtUtc)
                    .OrderByDescending(f => f.AtUtc)
                    .Select(f => (int?)f.OdometerKm)
                    .FirstOrDefaultAsync(ct);
                if (prev is int p0 && odo - p0 > 0)
                    row.ConsumptionPer100 = decimal.Round(row.Litres * 100m / (odo - p0), 1);
            }
            _db.PetroAppFills.Add(row);
            await _db.SaveChangesAsync(ct);
            added++;

            if (bus is null)
            {
                unmapped++;
                if (!unmappedPlates.Contains(d.PlateNumber ?? "—")) unmappedPlates.Add(d.PlateNumber ?? "—");
                continue;
            }

            // الترحيل المالي: نفس قيد التعبئة اليدوي (مصروف سولار بمركز تكلفة الحافلة / دائن بتروآب).
            var posted = await _fuel.AddAsync(actor, bus.Id, Fmt.ToCairo(d.AtUtc).ToString("yyyy-MM-dd"),
                d.Litres, d.Cost, d.ServiceFee, null,
                $"بتروآب — فاتورة {inv}" + (string.IsNullOrWhiteSpace(d.DriverName) ? "" : $" — سواق {d.DriverName}"), null, inv, ct);
            if (posted.Succeeded) row.FuelLogId = posted.Value!.Id;
            await _db.SaveChangesAsync(ct);
        }

        _db.PetroAppBatches.Add(new PetroAppBatch
        {
            BatchKey = key, AtUtc = _clock.UtcNow, RequestedBy = actor.UserName,
            Read = fills.Count, New = added, Duplicate = dup, Unmapped = unmapped,
            Note = unmappedPlates.Count == 0 ? null : "لوحات غير مربوطة: " + string.Join(" · ", unmappedPlates)
        });
        _audit.Log(actor, "استيراد تعبئات بتروآب", "PetroAppBatch", key,
            $"قرأ {fills.Count} · جديد {added} · مكرر {dup} · بلا ربط {unmapped}" +
            (unmappedPlates.Count == 0 ? "" : $" — لوحات: {string.Join(" · ", unmappedPlates)}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<BatchResult>.Ok(new BatchResult(key, fills.Count, added, dup, unmapped, unmappedPlates));
    }

    /// <summary>
    /// فهرس لوحات الحافلات: مطابقة تامة أولًا، ثم مطابقة رقم اللوحة الرقمي، ثم بادئة الرقم مع الحروف.
    /// السبب: عندنا اللوحة مسجّلة «734» وبتروآب ترسل «GFH-734» — التطابق الحرفي لا يربط شيئًا.
    /// </summary>
    public static Dictionary<string, Bus> PlateIndex(IEnumerable<Bus> buses)
    {
        var map = new Dictionary<string, Bus>(StringComparer.OrdinalIgnoreCase);
        var exactKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in buses)
        {
            var plateKey = NormalizePlate(b.PlateNumber);
            if (plateKey.Length > 0)
            {
                map.TryAdd(plateKey, b);
                exactKeys.Add(plateKey);
                // مفتاح «رقم اللوحة» يُضاف دائمًا — حتى للوحة فيها حروف («GFH-734» ⇒ «#734»)،
                // لأن ملف بتروآب قد يصل برقم المركبة وحده (أمر المالك ٢٨ ديسمبر: اربط من رقم اللوحة).
                var pd = new string(plateKey.Where(char.IsDigit).ToArray());
                if (pd.Length >= 2) map.TryAdd("#" + pd, b);
            }
            // رقم الحافلة نفسه احتياطًا أخيرًا (N)، ولو كانت لها لوحة مسجّلة.
            var num = new string((b.Number ?? string.Empty).Where(char.IsDigit).ToArray());
            if (num.Length >= 2) map.TryAdd("N" + num, b);
        }

        // قاعدة المالك ٣٠ ديسمبر (ثُبِّتت بلا سؤال يومي): لوحة بتروآب قد تنقص آخر رقم — «RNA-272» عندهم
        // و«RNA-2729» عندنا. تُطابَق تلقائيًا إذا تطابقت الحروف وكانت بادئة الرقم عندنا **وحيدة**.
        // إن تشابهت البادئات عند أكثر من حافلة، أو جاءت لوحة بلا مرشَّح، لا يُربط شيء ويُسأل المالك.
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in buses)
        {
            var key = NormalizePlate(b.PlateNumber);
            var letters = new string(key.Where(char.IsLetter).ToArray());
            var digits = new string(key.Where(char.IsDigit).ToArray());
            if (letters.Length < 2 || digits.Length < 3) continue;
            for (var len = digits.Length - 1; len >= 2; len--)
            {
                var prefix = letters + digits[..len];
                // التطابق التام لِحافلة أخرى يعلو دائمًا على مطابقة البادئة.
                if (exactKeys.Contains(prefix) || ambiguous.Contains(prefix)) continue;
                if (map.TryGetValue(prefix, out var existing))
                {
                    if (existing.Id != b.Id) { map.Remove(prefix); ambiguous.Add(prefix); }
                    continue;
                }
                map[prefix] = b;
            }
        }
        return map;
    }

    /// <summary>يجد الحافلة للوحة: تطابق تام، ثم لوحة رقمية تساوي آخر أرقام لوحة بتروآب (وفقط إن كانت فريدة).</summary>
    public static Bus? FindBus(IReadOnlyDictionary<string, Bus> index, string? plate)
    {
        var key = NormalizePlate(plate);
        if (key.Length == 0) return null;
        if (index.TryGetValue(key, out var exact)) return exact;
        var digits = new string(key.Where(char.IsDigit).ToArray());
        for (var len = Math.Min(4, digits.Length); len >= 2; len--)
            if (index.TryGetValue("#" + digits[^len..], out var byDigits)) return byDigits;
        for (var len = Math.Min(4, digits.Length); len >= 2; len--)
            if (index.TryGetValue("N" + digits[^len..], out var byNumber)) return byNumber;   // رقم الحافلة احتياطًا
        return null;
    }

    /// <summary>
    /// استبعاد تعبئة («ليست تبع كود باص») — أمر المالك ٢٩ ديسمبر: تُعلَّم ولا تُحذف،
    /// وتخرج من عدّاد «غير مربوطة» ومن حساب الوقود والتقارير. لا تُستبعد تعبئة مرحَّلة بقيد.
    /// </summary>
    public async Task<OperationResult<PetroAppFill>> ExcludeAsync(Actor actor, string? invoice, string? reason, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<PetroAppFill>.Fail("وسم التعبئة «غير منسوبة» من صلاحية المالك أو المدير.", "forbidden");
        var inv = (invoice ?? string.Empty).Trim();
        if (inv.Length == 0) return OperationResult<PetroAppFill>.Fail("رقم الفاتورة مطلوب.", "invoice_required");
        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) return OperationResult<PetroAppFill>.Fail("لا تعبئة بهذا الرقم.", "not_found");
        if (fill.FuelLogId is not null)
            return OperationResult<PetroAppFill>.Fail("التعبئة مرحَّلة على حافلة — اعكس قيدها أولًا ثم وسمها «غير منسوبة».", "posted");
        if (fill.ExcludedAtUtc is not null)
            return OperationResult<PetroAppFill>.Fail("التعبئة موسومة «غير منسوبة» بالفعل.", "already_excluded");

        // قرار المالك ٢٩ ديسمبر: المال دُفع فعلًا ⇒ يبقى مصروف وقود في دفاتر الشركة،
        // لكن **بلا مركز تكلفة حافلة** فلا يدخل تكلفة أي باص ولا تقارير وقود الحافلات.
        var day = Fmt.ToCairo(fill.AtUtc).ToString("yyyy-MM-dd");
        var memo = $"تعبئة بتروآب غير منسوبة — فاتورة {inv}" + (string.IsNullOrWhiteSpace(fill.PlateNumber) ? "" : $" — لوحة {fill.PlateNumber}");
        var lines = new List<(string Code, decimal Debit, decimal Credit, string? Memo)>
        {
            (FuelFillService.DieselAccount, fill.Cost, 0m, "تعبئة سولار غير منسوبة لحافلة")
        };
        if (fill.ServiceFee > 0) lines.Add((FuelFillService.CommissionAccount, fill.ServiceFee, 0m, "عمولة بتروآب غير منسوبة"));
        lines.Add((FuelFillService.SupplierAccount, 0m, fill.Cost + fill.ServiceFee, "بتروآب"));

        await _fuel.EnsureAccountsAsync(ct);   // 5080/5090 قد لا تكون في الدليل بعد
        var acc = new AccountingService(_db, _clock, _audit, _settings);
        var entry = await acc.AddEntryAsync(actor, day, memo, lines, fill.OfficeId, ct);
        if (!entry.Succeeded)
            return OperationResult<PetroAppFill>.Fail("لم يُرحَّل المصروف: " + entry.Error, "post_failed");

        fill.ExcludedAtUtc = _clock.UtcNow;
        fill.ExcludedByUserId = actor.UserId;
        fill.ExcludedReason = string.IsNullOrWhiteSpace(reason) ? "غير منسوبة لحافلة — المال مدفوع" : reason!.Trim();
        _audit.Log(actor, "وسم تعبئة بتروآب «غير منسوبة»", "PetroAppFill", fill.Id.ToString(),
            $"فاتورة {inv} — لوحة {fill.PlateNumber ?? "—"} — {Fmt.Money(fill.Cost)} بقي مصروفًا في 5080 بلا حافلة — قيد {entry.Value!.Reference} — {fill.ExcludedReason}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PetroAppFill>.Ok(fill);
    }

    /// <summary>تراجع عن استبعاد تعبئة — تعود «غير مربوطة» حتى تُربط بحافلة.</summary>
    public async Task<OperationResult<PetroAppFill>> UnexcludeAsync(Actor actor, string? invoice, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<PetroAppFill>.Fail("التراجع من صلاحية المالك أو المدير.", "forbidden");
        var inv = (invoice ?? string.Empty).Trim();
        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) return OperationResult<PetroAppFill>.Fail("لا تعبئة بهذا الرقم.", "not_found");
        if (fill.ExcludedAtUtc is null)
            return OperationResult<PetroAppFill>.Fail("التعبئة ليست موسومة «غير منسوبة».", "not_excluded");

        // التراجع يعكس قيد «غير منسوبة» فقط — لا يُعدّل قيدًا قائمًا ولا يحذفه.
        var entry = await _db.JournalEntries.Include(e => e.Lines)
            .Where(e => e.Memo.Contains("غير منسوبة") && e.Memo.Contains(inv))
            .OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct);
        if (entry is not null)
        {
            var acc = new AccountingService(_db, _clock, _audit, _settings);
            var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
            var rev = await acc.AddEntryAsync(actor, today,
                $"قيد عكسي — تراجع عن وسم «غير منسوبة» — فاتورة {inv} — أصل {entry.Reference}",
                entry.Lines.Select(l => (l.AccountCode, l.Credit, l.Debit, l.Memo)).ToList(), entry.OfficeId, ct);
            if (!rev.Succeeded) return OperationResult<PetroAppFill>.Fail("فشل عكس قيد «غير منسوبة»: " + rev.Error, "reversal_failed");
            rev.Value!.Reference = "JE-FIX-" + entry.Reference;
            rev.Value.SourceType = "adjust";
        }

        fill.ExcludedAtUtc = null;
        fill.ExcludedByUserId = null;
        fill.ExcludedReason = null;
        _audit.Log(actor, "تراجع عن وسم تعبئة بتروآب «غير منسوبة»", "PetroAppFill", fill.Id.ToString(), $"فاتورة {inv} — عادت غير مربوطة");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PetroAppFill>.Ok(fill);
    }

    /// <summary>
    /// «ترحيل المتأخرة»: يعيد محاولة ربط اللوحات ثم يُرحّل كل صف مسجّل بلا قيد محاسبي.
    /// لا يمسّ صفًّا له قيد، ولا يخترع مركز تكلفة: ما بقي بلا حافلة يبقى موسومًا ويُعدّ في الرد.
    /// </summary>
    public async Task<OperationResult<PostPendingResult>> PostPendingAsync(Actor actor, CancellationToken ct = default)
    {
        if (actor.Role is not (Role.Owner or Role.Manager))
            return OperationResult<PostPendingResult>.Fail("ترحيل تعبئات بتروآب من صلاحية المالك أو المدير.", "forbidden");

        var buses = await _db.Buses.AsNoTracking().ToListAsync(ct);
        var index = PlateIndex(buses);
        var pending = await _db.PetroAppFills.Where(f => f.FuelLogId == null).OrderBy(f => f.Id).ToListAsync(ct);

        int mapped = 0, posted = 0, failed = 0;
        var stillUnmapped = new List<string>();
        foreach (var row in pending)
        {
            if (row.BusId is null)
            {
                var bus = FindBus(index, row.PlateNumber);
                if (bus is not null)
                {
                    row.BusId = bus.Id;
                    row.OfficeId = bus.OfficeId;
                    mapped++;
                }
            }
            if (row.BusId is null)
            {
                if (!stillUnmapped.Contains(row.PlateNumber ?? "—")) stillUnmapped.Add(row.PlateNumber ?? "—");
                continue;
            }
            var postedRes = await _fuel.AddAsync(actor, row.BusId.Value, Fmt.ToCairo(row.AtUtc).ToString("yyyy-MM-dd"),
                row.Litres, row.Cost, row.ServiceFee, null,
                $"بتروآب — فاتورة {row.InvoiceNumber}" + (string.IsNullOrWhiteSpace(row.DriverName) ? "" : $" — سواق {row.DriverName}"),
                null, row.InvoiceNumber, ct);
            if (postedRes.Succeeded) { row.FuelLogId = postedRes.Value!.Id; posted++; }
            else failed++;
        }
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "ترحيل تعبئات بتروآب المتأخرة", "PetroAppFill", null,
            $"ربط {mapped} · رُحّل {posted} · فشل {failed} · بلا حافلة {stillUnmapped.Count}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PostPendingResult>.Ok(new PostPendingResult(mapped, posted, failed, stillUnmapped));
    }

    public sealed record PostPendingResult(int Mapped, int Posted, int Failed, IReadOnlyList<string> StillUnmappedPlates);

    /// <summary>لتر/١٠٠كم لكل حافلة من تعبئات بتروآب في الفترة.</summary>
    public async Task<IReadOnlyList<(int BusId, string BusNumber, decimal Litres, decimal? Per100, bool Over)>> ConsumptionAsync(
        DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var standard = await StandardPer100Async(ct);
        var tolerance = await TolerancePercentAsync(ct);
        var fills = await _db.PetroAppFills.AsNoTracking()
            .Where(f => f.AtUtc >= fromUtc && f.AtUtc < toUtc && f.BusId != null && f.ExcludedAtUtc == null).ToListAsync(ct);
        var buses = await _db.Buses.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Number, ct);
        return fills.GroupBy(f => f.BusId!.Value)
            .Select(g =>
            {
                var litres = g.Sum(x => x.Litres);
                var withCons = g.Where(x => x.ConsumptionPer100 is > 0).Select(x => x.ConsumptionPer100!.Value).ToList();
                var per100 = withCons.Count == 0 ? (decimal?)null : decimal.Round(withCons.Average(), 1);
                return (BusId: g.Key, BusNumber: buses.TryGetValue(g.Key, out var n) ? n : "#" + g.Key,
                    Litres: decimal.Round(litres, 2), Per100: per100, Over: OverLimit(per100, standard, tolerance));
            })
            .OrderByDescending(x => x.Per100 ?? 0m)
            .ToList();
    }
}
