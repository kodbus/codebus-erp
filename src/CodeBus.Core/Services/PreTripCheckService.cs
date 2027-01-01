using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// «فحص ما قبل الإقلاع» (طلب المالك ٢٦ ديسمبر — الفكرة الأولى من خمس).
/// القواعد الثابتة: كل بند له ثلاث حالات (سليم · ملاحظة · تالف)، ولا يُعلَّم الفحص «مكتملًا» حتى تُملأ كل بنوده،
/// وأي ملاحظة أو تالف يُنبّه الإدارة ويُنشئ طلب صيانة تلقائيًا مربوطًا بالحافلة والرحلة.
/// **لا يمنع إقلاع الرحلة ولا يوقف البيع** — يوثّق وينبّه فقط. ولا يُحذف فحص أبدًا: التصحيح بفحص جديد.
/// </summary>
public sealed class PreTripCheckService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PreTripCheckService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    /// <summary>بنود الفحص العشرة بالترتيب الذي يظهر للسائق.</summary>
    public static readonly (string Key, string Label)[] Catalog =
    {
        ("tires", "الإطارات"),
        ("lights", "الإنارة"),
        ("brakes", "الفرامل"),
        ("oil_water", "الزيت والمياه"),
        ("extinguisher", "طفاية الحريق"),
        ("triangle", "المثلث"),
        ("mirrors", "المرايا"),
        ("doors", "الأبواب"),
        ("ac", "التكييف"),
        ("clean", "النظافة")
    };

    /// <summary>
    /// البنود الخمسة المصوّرة (أمر المالك ٢٨ ديسمبر): تُعرض أمام العشرة القائمة ولا تُلغيها،
    /// ولكل واحد منها صورة إلزامية يلتقطها السائق من جواله.
    /// </summary>
    public static readonly (string Key, string Label)[] PhotoCatalog =
    {
        ("p_tires", "الإطارات"),
        ("p_lights", "الإنارة"),
        ("p_water", "المياه"),
        ("p_brakes", "الفرامل"),
        ("p_oil", "الزيت")
    };

    /// <summary>كل البنود بترتيب العرض: الخمسة المصوّرة أولًا ثم العشرة القائمة — لا بند يُحذف.</summary>
    public static IReadOnlyList<(string Key, string Label)> All { get; } =
        PhotoCatalog.Concat(Catalog).ToList();

    public static bool IsPhotoKey(string key) => PhotoCatalog.Any(c => c.Key == key);

    /// <summary>
    /// البنود الحرجة: إن لم تجتز رُفع تنبيه عاجل للمالك والمدير فورًا.
    /// قرار المالك ٢٨ ديسمبر (رسالته 288991570): الثلاثة — الفرامل والإطارات والزيت. لا تُنقص بلا أمره.
    /// </summary>
    public static readonly string[] CriticalKeys = { "p_brakes", "p_tires", "p_oil" };

    public static bool IsCritical(string key) => CriticalKeys.Contains(key);

    public static string LabelOf(string key) =>
        Catalog.FirstOrDefault(c => c.Key == key).Label ?? key;

    public static bool IsValidStatus(string? s) => s is "ok" or "note" or "fault";

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PreTripChecks (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TripId INTEGER NOT NULL DEFAULT 0, BusId INTEGER NOT NULL DEFAULT 0,
  OfficeId INTEGER NOT NULL DEFAULT 0, CheckedByName TEXT NULL, CheckedByUserId INTEGER NOT NULL DEFAULT 0,
  StartedAtUtc TEXT NOT NULL, CompletedAtUtc TEXT NULL, Status TEXT NOT NULL DEFAULT 'draft',
  NotesCount INTEGER NOT NULL DEFAULT 0, FaultsCount INTEGER NOT NULL DEFAULT 0, Summary TEXT NULL);", ct);
            await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PreTripCheckItems (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CheckId INTEGER NOT NULL DEFAULT 0, Key TEXT NOT NULL DEFAULT '',
  Label TEXT NOT NULL DEFAULT '', Status TEXT NOT NULL DEFAULT 'pending', Note TEXT NULL);", ct);
        }
        catch { /* القاعدة الحيّة تُنشئها في DatabaseInitializer */ }
    }

    /// <summary>بند واحد كما يملؤه السائق.</summary>
    public sealed record ItemInput(string Key, string? Status, string? Note);

    public sealed record ItemRow(string Key, string Label, string Status, string? Note, string? PhotoPath = null);

    public sealed record CheckRow(int Id, int TripId, int BusId, string? CheckedByName, DateTime StartedAtUtc,
        DateTime? CompletedAtUtc, string Status, int NotesCount, int FaultsCount, string? Summary,
        IReadOnlyList<ItemRow> Items, string? PhotoPath = null, string? SignaturePath = null)
    {
        public string StatusName => PreTripCheck.StatusName(Status);
        public int FilledCount => Items.Count(i => i.Status != "pending");
        public int TotalCount => Items.Count;
        public bool IsComplete => TotalCount > 0 && FilledCount == TotalCount;
    }

    /// <summary>
    /// الفحص الحالي للرحلة: مسودة قائمة إن وُجدت، وإلا مسودة جديدة بكل البنود فارغة (لا كتابة على القاعدة هنا).
    /// </summary>
    public async Task<CheckRow> DraftForTripAsync(int tripId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var existing = await _db.PreTripChecks.AsNoTracking()
            .Where(c => c.TripId == tripId && c.Status == "draft")
            .OrderByDescending(c => c.Id).FirstOrDefaultAsync(ct);
        if (existing is not null) return await LoadAsync(existing.Id, ct) ?? EmptyDraft(tripId);
        return EmptyDraft(tripId);
    }

    private static CheckRow EmptyDraft(int tripId) => new(0, tripId, 0, null, DateTime.UtcNow, null, "draft", 0, 0, null,
        All.Select(c => new ItemRow(c.Key, c.Label, "pending", null)).ToList());

    public async Task<CheckRow?> LoadAsync(int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var c = await _db.PreTripChecks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return null;
        var items = await _db.PreTripCheckItems.AsNoTracking().Where(i => i.CheckId == id).OrderBy(i => i.Id).ToListAsync(ct);
        return new CheckRow(c.Id, c.TripId, c.BusId, c.CheckedByName, c.StartedAtUtc, c.CompletedAtUtc,
            c.StatusCode, c.NotesCount, c.FaultsCount, c.Summary,
            items.Select(i => new ItemRow(i.Key, i.Label, i.Status, i.Note, i.PhotoPath)).ToList(),
            c.PhotoPath, c.SignaturePath);
    }

    /// <summary>آخر فحص مكتمل/بملاحظات لكل حافلة — لسجل الحافلة (آخر فحص وتاريخه ومن فحصه).</summary>
    public async Task<CheckRow?> LastForBusAsync(int busId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var c = await _db.PreTripChecks.AsNoTracking()
            .Where(x => x.BusId == busId && x.Status != "draft")
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        return c is null ? null : await LoadAsync(c.Id, ct);
    }

    /// <summary>آخر ثلاث ملاحظات/أعطال على الحافلة (بنود بحالة ملاحظة أو تالف).</summary>
    public async Task<IReadOnlyList<(DateTime AtUtc, string Label, string Status, string? Note, string? By)>>
        LastIssuesAsync(int busId, int take = 3, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var checks = await _db.PreTripChecks.AsNoTracking()
            .Where(x => x.BusId == busId && x.Status != "draft")
            .OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
        if (checks.Count == 0) return Array.Empty<(DateTime, string, string, string?, string?)>();
        var ids = checks.Select(c => c.Id).ToList();
        var items = await _db.PreTripCheckItems.AsNoTracking()
            .Where(i => ids.Contains(i.CheckId) && (i.Status == "note" || i.Status == "fault"))
            .ToListAsync(ct);
        var result = new List<(DateTime, string, string, string?, string?)>();
        foreach (var c in checks)
        {
            foreach (var i in items.Where(x => x.CheckId == c.Id))
                result.Add((c.CompletedAtUtc ?? c.StartedAtUtc, i.Label, PreTripCheckItem.StatusName(i.Status), i.Note, c.CheckedByName));
            if (result.Count >= take) break;
        }
        return result.Take(take).ToList();
    }

    public sealed record SaveResult(bool Ok, string Message, CheckRow? Check, int MaintenanceTicketId, bool AlertRaised);

    /// <summary>
    /// حفظ الفحص. لا يُعلَّم «مكتملًا» حتى تُملأ كل البنود؛ والملاحظة أو التالف يرفع تنبيهًا للإدارة
    /// ويُنشئ طلب صيانة تلقائيًا لكل بند معطوب. كل حفظ يُكتب في سجل التغيير، ولا حذف.
    /// </summary>
    public async Task<SaveResult> SaveAsync(Actor actor, int tripId, int busId, string? checkedByName,
        IEnumerable<ItemInput> items, CancellationToken ct = default)
        => await SaveAsync(actor, tripId, busId, checkedByName, null, items, ct);

    /// <summary>حفظ الفحص مع صورة موقَّعة (الدفعة ب): الصورة تُخزَّن مع الفحص ويُذكر مسارها.</summary>
    public async Task<SaveResult> SaveAsync(Actor actor, int tripId, int busId, string? checkedByName, string? photoPath,
        IEnumerable<ItemInput> items, CancellationToken ct = default)
        => await SaveAsync(actor, tripId, busId, checkedByName, photoPath, items, null, null, ct);

    /// <summary>
    /// حفظ الفحص مع الصور الموقَّعة (أمر المالك ٢٨ ديسمبر): صورة لكل بند من الخمسة المصوّرة،
    /// وتوقيع من فحص من جواله. لا يُعلَّم الفحص مكتملًا وبند مصوَّر بلا صورة أو بلا توقيع.
    /// </summary>
    public async Task<SaveResult> SaveAsync(Actor actor, int tripId, int busId, string? checkedByName, string? photoPath,
        IEnumerable<ItemInput> items, IReadOnlyDictionary<string, string>? itemPhotos, string? signaturePath,
        CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tripId, ct);
        if (trip is null) return new SaveResult(false, "الرحلة غير موجودة.", null, 0, false);
        var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == busId, ct);
        if (bus is null) return new SaveResult(false, "الحافلة غير موجودة.", null, 0, false);

        var list = items.Where(i => All.Any(c => c.Key == i.Key)).ToList();
        if (list.Any(i => i.Status is not null && !IsValidStatus(i.Status)))
            return new SaveResult(false, "حالة بند غير معروفة — استخدم: سليم أو ملاحظة أو تالف.", null, 0, false);

        var by = string.IsNullOrWhiteSpace(checkedByName) ? actor.UserName : checkedByName!.Trim();
        var now = _clock.UtcNow;
        var check = await _db.PreTripChecks
            .Where(c => c.TripId == tripId && c.Status == "draft")
            .OrderByDescending(c => c.Id).FirstOrDefaultAsync(ct);
        if (check is null)
        {
            check = new PreTripCheck { TripId = tripId, BusId = busId, OfficeId = trip.OfficeId, StartedAtUtc = now };
            _db.PreTripChecks.Add(check);
            await _db.SaveChangesAsync(ct);
            foreach (var c in All)
                _db.PreTripCheckItems.Add(new PreTripCheckItem { CheckId = check.Id, Key = c.Key, Label = c.Label, Status = "pending" });
            await _db.SaveChangesAsync(ct);
        }

        if (!string.IsNullOrWhiteSpace(photoPath)) check.PhotoPath = photoPath!.Trim();
        if (!string.IsNullOrWhiteSpace(signaturePath))
        {
            check.SignaturePath = signaturePath!.Trim();
            check.SignedAtUtc = now;
        }

        var existing = await _db.PreTripCheckItems.Where(i => i.CheckId == check.Id).ToListAsync(ct);
        foreach (var input in list)
        {
            var row = existing.FirstOrDefault(r => r.Key == input.Key);
            if (row is null) continue;
            if (input.Status is null) continue;
            row.Status = input.Status;
            row.Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note!.Trim();
            if (itemPhotos is not null && itemPhotos.TryGetValue(input.Key, out var ip) && !string.IsNullOrWhiteSpace(ip))
                row.PhotoPath = ip.Trim();
        }
        await _db.SaveChangesAsync(ct);

        var all = await _db.PreTripCheckItems.Where(i => i.CheckId == check.Id).ToListAsync(ct);
        var notes = all.Where(i => i.Status == "note").ToList();
        var faults = all.Where(i => i.Status == "fault").ToList();
        // أمر المالك ٢٨ ديسمبر: خمسة بنود بالصور وتوقيع من فحص — لا اكتمال بلا صورة لكل بند مصوَّر ولا بلا توقيع.
        var photoMissing = all.Where(i => i.Status != "pending" && IsPhotoKey(i.Key) && string.IsNullOrWhiteSpace(i.PhotoPath))
            .Select(i => i.Label).ToList();
        var signatureMissing = string.IsNullOrWhiteSpace(check.SignaturePath);
        var complete = all.All(i => i.Status != "pending") && photoMissing.Count == 0 && !signatureMissing;
        check.NotesCount = notes.Count;
        check.FaultsCount = faults.Count;
        check.CheckedByName = by;
        check.CheckedByUserId = actor.UserId;
        check.Status = complete ? (notes.Count + faults.Count > 0 ? "incomplete" : "complete") : "draft";
        check.CompletedAtUtc = complete ? now : null;
        check.Summary = (notes.Count + faults.Count) == 0 ? null
            : string.Join(" · ", notes.Select(n => $"{n.Label}: ملاحظة").Concat(faults.Select(f => $"{f.Label}: تالف")));
        await _db.SaveChangesAsync(ct);

        var alertRaised = false;
        var ticketId = 0;
        if (notes.Count + faults.Count > 0)
        {
            var details = string.Join(" · ", notes.Select(n => $"{n.Label} (ملاحظة)" + (n.Note is null ? "" : $": {n.Note}"))
                .Concat(faults.Select(f => $"{f.Label} (تالف)" + (f.Note is null ? "" : $": {f.Note}"))));
            await new NotificationService(_db, _clock).RaiseAsync("pretrip",
                $"فحص قبل الإقلاع: {faults.Count} تالف و{notes.Count} ملاحظة — حافلة {bus.Number}",
                $"رحلة {trip.Code} · فحصها {by} · {details}", trip.OfficeId, ct);
            alertRaised = true;

            // البند الحرج (الفرامل والإطارات): تنبيه عاجل يصل المالك والمدير فورًا، لا مجرد تنبيه إدارة.
            var failedCritical = faults.Where(f => IsCritical(f.Key)).Select(f => f.Label).ToList();
            if (failedCritical.Count > 0)
            {
                await new NotificationService(_db, _clock).RaiseAsync("pretrip_critical",
                    $"فحص قبل الإقلاع — بند حرج لم يجتز: {string.Join(" و", failedCritical)} — حافلة {bus.Number}",
                    $"رحلة {trip.Code} · فحصها {by} · البنود الحرجة التي لم تجتز: {string.Join(" · ", failedCritical)}"
                        + (check.SignedAtUtc is null ? "" : $" · وُقّع في {check.SignedAtUtc:yyyy-MM-dd HH:mm}"),
                    "trip", tripId, trip.OfficeId, ct);
            }

            // طلب صيانة تلقائي لكل بند تالف (مربوط بالحافلة، ووصفه يذكر الرحلة).
            if (faults.Count > 0)
            {
                var maintenance = new MaintenanceTicketService(_db, _clock, _audit);
                foreach (var f in faults)
                {
                    var t = await maintenance.CreateFromInspectionAsync(bus.Id, f.Label,
                        $"تالف في «{f.Label}» — فحص ما قبل الإقلاع لرحلة {trip.Code}" + (f.Note is null ? "" : $" · {f.Note}"),
                        by, ct);
                    if (t is not null) ticketId = t.Id;
                }
            }
        }

        _audit.Log(actor, "فحص ما قبل الإقلاع", "PreTripCheck", check.Id.ToString(),
            $"رحلة {trip.Code} — حافلة {bus.Number} — فحصها {by} — الحالة {PreTripCheck.StatusName(check.Status)} — ملاحظات {notes.Count} · تالف {faults.Count}"
            + (check.Summary is null ? "" : $" — {check.Summary}"));
        await _db.SaveChangesAsync(ct);

        var saved = await LoadAsync(check.Id, ct);
        string? message = null;
        if (photoMissing.Count > 0)
            message = $"حُفظ الفحص، ولم يُعلَّم مكتملًا: بند مصوَّر بلا صورة ({string.Join(" · ", photoMissing)}). صوّر البند ثم احفظ.";
        else if (all.All(i => i.Status != "pending") && signatureMissing)
            message = "حُفظ الفحص، ولم يُعلَّم مكتملًا: يحتاج توقيع من فحصه من الجوال قبل الإقلاع.";
        message ??= complete
            ? (notes.Count + faults.Count > 0
                ? $"سُجّل الفحص بملاحظات: {faults.Count} تالف و{notes.Count} ملاحظة — أُرسل تنبيه للإدارة" + (ticketId > 0 ? " وفُتح طلب صيانة." : ".")
                : "سُجّل الفحص مكتملًا — كل البنود سليمة.")
            : $"حُفظ الفحص ناقصًا: مملوء {all.Count(i => i.Status != "pending")} من {all.Count} بندًا. لا يُعلَّم مكتملًا حتى تُملأ الباقي.";
        return new SaveResult(true, message, saved, ticketId, alertRaised);
    }
}
