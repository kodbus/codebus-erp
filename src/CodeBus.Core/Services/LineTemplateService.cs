using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>قالب خط كما يُعرض في الشاشة والقائمة المنسدلة.</summary>
public sealed record LineTemplateView(
    int Id, string Name, string OriginCity, string DestinationCity, string DepartureTime,
    decimal TicketPrice, int? OfficeId, bool IsActive, DateTime CreatedAtUtc);

/// <summary>
/// قوالب الخط (طلب main ٢٧ ديسمبر): تُدير قائمة قوالب محفوظة وتقترح سعرًا من تاريخ الرحلات.
/// لا تحذف قالبًا: التوقيف والإرجاع فقط، ولكل تغيير سطر في سجل التدقيق.
/// </summary>
public sealed class LineTemplateService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public LineTemplateService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    /// <summary>إدارة القوالب للمالك والمدير؛ الاستخدام متاح لمن يملك إنشاء رحلة.</summary>
    public static bool CanManage(Actor actor) => actor.Role is Role.Owner or Role.Manager;

    /// <summary>وقت بصيغة HH:mm فقط؛ يُقبل H:mm ويُطبَّع.</summary>
    public static bool TryNormalizeTime(string? raw, out string hhmm)
    {
        hhmm = string.Empty;
        var text = (raw ?? string.Empty).Trim();
        if (text.Length is < 4 or > 5) return false;
        var parts = text.Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return false;
        if (h is < 0 or > 23 || m is < 0 or > 59) return false;
        hhmm = $"{h:00}:{m:00}";
        return true;
    }

    public async Task<IReadOnlyList<LineTemplateView>> ListAsync(Actor actor, bool includeInactive = false, int? officeId = null, CancellationToken ct = default)
    {
        var q = _db.LineTemplates.AsNoTracking().AsQueryable();
        if (!includeInactive) q = q.Where(t => t.IsActive);
        var scope = actor.SeesAllOffices ? officeId : actor.OfficeId;
        if (scope is not null) q = q.Where(t => t.OfficeId == null || t.OfficeId == scope);
        var rows = await q.OrderBy(t => t.Name).ThenBy(t => t.Id).ToListAsync(ct);
        return rows.Select(View).ToList();
    }

    /// <summary>
    /// اقتراح قوالب من الرحلات السابقة (البند ٢٣): إن لم يُحفظ قالب بعد، لا تبقى الخانة فارغة.
    /// يأخذ لكل خط آخر سعر وأشهر وقت انطلاق، بمعرّف سالب حتى لا يُخلط بقالب محفوظ.
    /// </summary>
    public async Task<IReadOnlyList<LineTemplateView>> SuggestionsFromTripsAsync(int? officeId, int take = 12, CancellationToken ct = default)
    {
        var since = _clock.UtcNow.AddDays(-60);
        var q = _db.Trips.AsNoTracking().Where(t => t.DepartureAtUtc >= since && t.LineName != null && t.LineName != "");
        if (officeId is not null) q = q.Where(t => t.OfficeId == officeId);
        var rows = await q.OrderByDescending(t => t.DepartureAtUtc).Take(400)
            .Select(t => new { t.LineName, t.OriginCity, t.DestinationCity, t.TicketPrice, t.DepartureAtUtc })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.LineName!.Trim())
            .Select(g =>
            {
                var last = g.First();
                var time = g.GroupBy(r => Fmt.ToCairo(r.DepartureAtUtc).ToString("HH:mm"))
                    .OrderByDescending(x => x.Count()).First().Key;
                var price = g.Select(r => r.TicketPrice).Where(p => p > 0).DefaultIfEmpty(0m)
                    .GroupBy(p => p).OrderByDescending(x => x.Count()).First().Key;
                return new LineTemplateView(-(Math.Abs(g.Key.GetHashCode()) % 100000 + 1), g.Key,
                    last.OriginCity ?? "", last.DestinationCity ?? "", time, price, null, true, _clock.UtcNow);
            })
            .OrderByDescending(t => t.CreatedAtUtc)
            .Take(take)
            .ToList();
    }

    /// <summary>
    /// أمر المالك ٢:٠٦ ص: قائمة «قالب الخط» في «إنشاء رحلة» لا تكون على قالب واحد — تُدمج الخطوط
    /// المسعّرة في /Routes (من/إلى/الأجرة) مع القوالب المحفوظة. المعرّف سالب بنطاق مستقل عن اقتراحات
    /// الرحلات، ولا يُحفظ شيء: الاختيار يملأ الحقول فقط. وقت الانطلاق يبقى فارغًا لأن الخط المسعّر لا وقت له.
    /// </summary>
    public async Task<IReadOnlyList<LineTemplateView>> SuggestionsFromRoutesAsync(int? officeId, CancellationToken ct = default)
    {
        var q = _db.Routes.AsNoTracking().Where(r => r.IsActive);
        if (officeId is not null) q = q.Where(r => r.OfficeId == null || r.OfficeId == officeId);
        var rows = await (from r in q
                          join f in _db.Stations.AsNoTracking() on r.FromStationId equals f.Id
                          join t in _db.Stations.AsNoTracking() on r.ToStationId equals t.Id
                          select new { r.Id, From = f.Name, To = t.Name, r.Fare })
                         .ToListAsync(ct);
        return rows
            .Where(r => !string.IsNullOrWhiteSpace(r.From) && !string.IsNullOrWhiteSpace(r.To))
            .Select(r => new LineTemplateView(-2000000 - r.Id, $"{r.From} ← {r.To}", r.From, r.To, "", r.Fare, null, true, _clock.UtcNow))
            .ToList();
    }

    private static LineTemplateView View(LineTemplate t) => new(
        t.Id, t.Name, t.OriginCity, t.DestinationCity, t.DepartureTime, t.TicketPrice, t.OfficeId, t.IsActive, t.CreatedAtUtc);

    public async Task<OperationResult<LineTemplateView>> SaveAsync(Actor actor, int id, string? name, string? originCity,
        string? destinationCity, string? departureTime, decimal ticketPrice, int? officeId, CancellationToken ct = default)
    {
        if (!CanManage(actor)) return OperationResult<LineTemplateView>.Fail("إدارة قوالب الخط من صلاحية المالك أو المدير فقط.", "forbidden");

        var cleanName = (name ?? string.Empty).Trim();
        var origin = (originCity ?? string.Empty).Trim();
        var dest = (destinationCity ?? string.Empty).Trim();
        if (cleanName.Length == 0) return OperationResult<LineTemplateView>.Fail("اسم القالب مطلوب.", "name_required");
        if (origin.Length == 0) return OperationResult<LineTemplateView>.Fail("مدينة الانطلاق مطلوبة.", "origin_required");
        if (dest.Length == 0) return OperationResult<LineTemplateView>.Fail("مدينة الوصول مطلوبة.", "dest_required");
        if (string.Equals(origin, dest, StringComparison.Ordinal)) return OperationResult<LineTemplateView>.Fail("مدينة الانطلاق والوصول لا تكونان واحدة.", "same_city");
        if (!TryNormalizeTime(departureTime, out var time)) return OperationResult<LineTemplateView>.Fail("وقت الانطلاق غير صحيح (مثال 08:00).", "bad_time");
        if (ticketPrice < 0) return OperationResult<LineTemplateView>.Fail("سعر التذكرة لا يكون سالبًا.", "bad_price");

        LineTemplate? row = null;
        if (id > 0)
        {
            row = await _db.LineTemplates.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (row is null) return OperationResult<LineTemplateView>.Fail("القالب غير موجود.", "not_found");
            if (!actor.SeesAllOffices && row.OfficeId is not null && row.OfficeId != actor.OfficeId)
                return OperationResult<LineTemplateView>.Fail("هذا القالب يتبع مكتبًا آخر.", "forbidden");
        }

        // منع التكرار: نفس الاسم والمدينتين والوقت بين القوالب السارية.
        var duplicate = await _db.LineTemplates.AsNoTracking().AnyAsync(t =>
            t.Id != id && t.IsActive && t.Name == cleanName && t.OriginCity == origin &&
            t.DestinationCity == dest && t.DepartureTime == time, ct);
        if (duplicate) return OperationResult<LineTemplateView>.Fail("يوجد قالب سارٍ بنفس الاسم والمدينتين والوقت.", "duplicate");

        if (row is null)
        {
            row = new LineTemplate
            {
                Name = cleanName, OriginCity = origin, DestinationCity = dest, DepartureTime = time,
                TicketPrice = ticketPrice, OfficeId = officeId ?? (actor.SeesAllOffices ? null : actor.OfficeId),
                IsActive = true, CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId
            };
            _db.LineTemplates.Add(row);
            _audit.Log(actor, "إضافة قالب خط", "LineTemplate", null,
                $"{cleanName} — {origin} ← {dest} · {time}" + (ticketPrice > 0 ? $" · سعر {ticketPrice:0.##}" : string.Empty));
        }
        else
        {
            var before = $"{row.Name} — {row.OriginCity} ← {row.DestinationCity} · {row.DepartureTime} · {row.TicketPrice:0.##}";
            row.Name = cleanName; row.OriginCity = origin; row.DestinationCity = dest; row.DepartureTime = time;
            row.TicketPrice = ticketPrice;
            if (actor.SeesAllOffices) row.OfficeId = officeId;
            _audit.Log(actor, "تعديل قالب خط", "LineTemplate", row.Id.ToString(),
                $"قديم: {before} ← جديد: {cleanName} — {origin} ← {dest} · {time} · {ticketPrice:0.##}");
        }

        await _db.SaveChangesAsync(ct);
        return OperationResult<LineTemplateView>.Ok(View(row));
    }

    /// <summary>إيقاف القالب أو إرجاعه — لا حذف للصف أبدًا.</summary>
    public async Task<OperationResult> SetActiveAsync(Actor actor, int id, bool active, string? reason, CancellationToken ct = default)
    {
        if (!CanManage(actor)) return OperationResult.Fail("إدارة قوالب الخط من صلاحية المالك أو المدير فقط.", "forbidden");
        var row = await _db.LineTemplates.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (row is null) return OperationResult.Fail("القالب غير موجود.", "not_found");
        if (row.IsActive == active) return OperationResult.Fail(active ? "القالب سارٍ أصلًا." : "القالب موقوف أصلًا.", "no_change");

        row.IsActive = active;
        row.VoidedAtUtc = active ? null : _clock.UtcNow;
        row.VoidedByUserId = active ? null : actor.UserId;
        row.VoidReason = active ? null : (string.IsNullOrWhiteSpace(reason) ? "إيقاف قالب خط" : reason!.Trim());
        _audit.Log(actor, active ? "إرجاع قالب خط" : "إيقاف قالب خط", "LineTemplate", row.Id.ToString(),
            row.Name + (active ? string.Empty : " — السبب: " + row.VoidReason));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// متوسط سعر التذكرة لكل خط خلال آخر ١٨٠ يومًا (بلا الرحلات الملغاة وبلا سعر صفر) —
    /// يُعرض بجانب خانة السعر كاقتراح فقط، ولا يُكتب تلقائيًا ولا يُلزم أحدًا.
    /// (المتوسط يُحسب في الذاكرة لأن SQLite لا يجمع decimals.)
    /// </summary>
    public async Task<IReadOnlyDictionary<string, decimal>> LinePriceHintsAsync(CancellationToken ct = default)
    {
        var since = _clock.UtcNow.AddDays(-180);
        var rows = await _db.Trips.AsNoTracking()
            .Where(t => t.Status != TripStatus.Cancelled && t.TicketPrice > 0 && t.LineName != "" && t.DepartureAtUtc >= since)
            .Select(t => new { t.LineName, t.TicketPrice })
            .ToListAsync(ct);
        var map = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var g in rows.GroupBy(r => (r.LineName ?? string.Empty).Trim()).Where(g => g.Key.Length > 0))
            map[g.Key] = Math.Round(g.Average(x => x.TicketPrice), 2, MidpointRounding.AwayFromZero);
        return map;
    }

    /// <summary>
    /// سعر مقترح لخانة التذكرة: متوسط أسعار آخر ١٠ رحلات سارية على نفس اسم الخط،
    /// وإن لم توجد رحلات يُعاد سعر القالب. صفر = لا اقتراح.
    /// </summary>
    public async Task<decimal> SuggestPriceAsync(string? lineName, decimal templatePrice = 0, CancellationToken ct = default)
    {
        var name = (lineName ?? string.Empty).Trim();
        if (name.Length > 0)
        {
            var prices = await _db.Trips.AsNoTracking()
                .Where(t => t.LineName == name && t.Status != TripStatus.Cancelled && t.TicketPrice > 0)
                .OrderByDescending(t => t.DepartureAtUtc)
                .Select(t => t.TicketPrice)
                .Take(10)
                .ToListAsync(ct);
            if (prices.Count > 0) return Math.Round(prices.Average(), 2, MidpointRounding.AwayFromZero);
        }
        return templatePrice > 0 ? templatePrice : 0m;
    }
}
