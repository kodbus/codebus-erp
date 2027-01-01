using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>الخطوط: من موقف إلى موقف بأجرة ومسافة، ولا يُقبل خط بلا موقفين مختلفين أو بأجرة سالبة.</summary>
public sealed class RouteService
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;

    public RouteService(CodeBusDbContext db, AuditService audit)
    {
        _db = db; _audit = audit;
    }

    private static bool _columnsChecked;

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Routes (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ExternalId TEXT NULL,
  FromStationId INTEGER NOT NULL, ToStationId INTEGER NOT NULL,
  Fare TEXT NOT NULL DEFAULT '0', Km INTEGER NOT NULL DEFAULT 0, Hours TEXT NOT NULL DEFAULT '0',
  OfficeId INTEGER NULL, IsActive INTEGER NOT NULL DEFAULT 1,
  StopsJson TEXT NULL, FaresJson TEXT NULL);", ct);

        // قواعد قائمة أُنشئت قبل إضافة أعمدة الأسعار: تُضاف مرة واحدة لكل تشغيل.
        if (_columnsChecked) return;
        foreach (var column in new[] { "StopsJson", "FaresJson" })
        {
            try { await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE Routes ADD COLUMN {column} TEXT NULL;", ct); }
            catch { /* العمود موجود بالفعل */ }
        }
        _columnsChecked = true;
    }

    public async Task<IReadOnlyList<RouteView>> ListAsync(int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.Routes.AsNoTracking().AsQueryable();
        if (officeId is not null) q = q.Where(r => r.OfficeId == officeId);
        var routes = await q.OrderBy(r => r.Id).ToListAsync(ct);
        var stations = await _db.Stations.AsNoTracking().ToListAsync(ct);
        string Name(int id) => stations.FirstOrDefault(s => s.Id == id)?.Name ?? "—";

        return routes.Select(r => new RouteView(
            r.Id, Name(r.FromStationId), Name(r.ToStationId), r.Fare, r.Km, r.Hours, r.IsActive, r.Group)).ToList();
    }

    public async Task<OperationResult<Route>> AddAsync(
        Actor actor, int fromStationId, int toStationId, decimal fare, int km, decimal hours,
        int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult<Route>.Fail("إدارة الخطوط من صلاحية المالك فقط.", "forbidden");
        if (fromStationId == toStationId) return OperationResult<Route>.Fail("الخط يحتاج موقفين مختلفين.", "same_station");
        if (fare < 0) return OperationResult<Route>.Fail("الأجرة لا تكون سالبة.", "invalid_fare");
        if (km < 0 || hours < 0) return OperationResult<Route>.Fail("المسافة والمدة لا تكونان سالبتين.", "invalid_numbers");

        var stations = await _db.Stations.Where(s => s.Id == fromStationId || s.Id == toStationId).ToListAsync(ct);
        if (stations.Count != 2) return OperationResult<Route>.Fail("أحد الموقفين غير موجود.", "station_not_found");
        if (await _db.Routes.AnyAsync(r => r.FromStationId == fromStationId && r.ToStationId == toStationId, ct))
            return OperationResult<Route>.Fail("هذا الخط مسجَّل بالفعل.", "duplicate");

        var route = new Route
        {
            FromStationId = fromStationId, ToStationId = toStationId,
            Fare = decimal.Round(fare, 2), Km = km, Hours = hours, OfficeId = officeId, IsActive = true,
            Group = TripGroupRules.Derive(stations.First(s => s.Id == fromStationId).Name)
        };
        _db.Routes.Add(route);
        await _db.SaveChangesAsync(ct);

        _audit.Log(actor, "إضافة خط", "Route", route.Id.ToString(),
            $"{stations.First(s => s.Id == fromStationId).Name} ← {stations.First(s => s.Id == toStationId).Name} — {Fmt.Money(fare)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Route>.Ok(route);
    }

    /// <summary>كل الخطوط كصفوف خام (تحتاجها شاشة أسعار المحطات).</summary>
    public async Task<IReadOnlyList<Route>> RawListAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        return await _db.Routes.AsNoTracking().OrderBy(r => r.Id).ToListAsync(ct);
    }

    /// <summary>محطات الخط بالترتيب؛ إن لم تُحدَّد فمن/إلى.</summary>
    public static IReadOnlyList<int> ParseStops(Route r)
    {
        var ids = new List<int>();
        if (!string.IsNullOrWhiteSpace(r.StopsJson))
            foreach (var part in r.StopsJson.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (int.TryParse(part, out var id) && id > 0 && !ids.Contains(id)) ids.Add(id);
        if (ids.Count == 0)
        {
            ids.Add(r.FromStationId);
            if (r.ToStationId != r.FromStationId) ids.Add(r.ToStationId);
        }
        return ids;
    }

    /// <summary>أسعار المحطات المحفوظة للخط.</summary>
    public static IReadOnlyDictionary<int, decimal> ParseFares(Route r)
    {
        var map = new Dictionary<int, decimal>();
        if (string.IsNullOrWhiteSpace(r.FaresJson)) return map;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(r.FaresJson);
            foreach (var p in doc.RootElement.EnumerateObject())
                if (int.TryParse(p.Name, out var id) && p.Value.TryGetDecimal(out var v) && v > 0) map[id] = v;
        }
        catch { /* ملف أسعار تالف لا يُسقط الشاشة */ }
        return map;
    }

    /// <summary>حفظ أسعار المحطات للخط. القيمة الفارغة تعني «سعر الرحلة كما هو».</summary>
    /// <summary>أمر المالك ١:٥٦ — تعديل خط مسعّر (من/إلى/الأجرة/المسافة/المدة) بسطر تدقيق.</summary>
    public async Task<OperationResult> UpdateAsync(Actor actor, int routeId, int fromStationId, int toStationId,
        decimal fare, int km, decimal hours, string? group = null, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("تعديل الخطوط من صلاحية المالك أو المدير.", "forbidden");
        await EnsureTableAsync(ct);
        var route = await _db.Routes.FirstOrDefaultAsync(r => r.Id == routeId, ct);
        if (route is null) return OperationResult.Fail("الخط غير موجود.", "not_found");
        if (fromStationId == toStationId) return OperationResult.Fail("الخط يحتاج موقفين مختلفين.", "same_station");
        if (fare < 0) return OperationResult.Fail("الأجرة لا تكون سالبة.", "invalid_fare");
        if (km < 0 || hours < 0) return OperationResult.Fail("المسافة والمدة لا تكونان سالبتين.", "invalid_numbers");
        var names = await _db.Stations.AsNoTracking().Where(s => s.Id == fromStationId || s.Id == toStationId)
            .Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        if (names.Count != 2) return OperationResult.Fail("أحد الموقفين غير موجود.", "station_not_found");
        if (await _db.Routes.AnyAsync(r => r.Id != routeId && r.FromStationId == fromStationId && r.ToStationId == toStationId, ct))
            return OperationResult.Fail("يوجد خط آخر بنفس الموقفين.", "duplicate");

        var before = $"{route.Fare:0.##} / {route.Km} كم / {route.Hours:0.##} س";
        route.FromStationId = fromStationId;
        route.ToStationId = toStationId;
        route.Fare = decimal.Round(fare, 2);
        route.Km = km;
        route.Hours = hours;
        // أمر المالك ٢:١٨ ص: المجموعة تُعدَّل يدويًا، وإن تُركت فارغة تُشتق من مدينة الانطلاق.
        route.Group = TripGroupRules.Normalize(group, names.First(n => n.Id == fromStationId).Name);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعديل خط مسعّر", "Route", route.Id.ToString(),
            $"{names.First(n => n.Id == fromStationId).Name} ← {names.First(n => n.Id == toStationId).Name} — كان {before} — صار {route.Fare:0.##} / {route.Km} كم / {route.Hours:0.##} س");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// أمر المالك ١:٥٦ — حذف خط غير مستخدم في أي رحلة سارية؛ وإن كان مستخدمًا **يُعطَّل** ولا يُحذف،
    /// فلا يظهر في قوائم الإنشاء ولا يُمسّ ما سبق.
    /// </summary>
    public async Task<OperationResult<string>> DeleteOrDisableAsync(Actor actor, int routeId, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult<string>.Fail("حذف الخطوط من صلاحية المالك أو المدير.", "forbidden");
        await EnsureTableAsync(ct);
        var route = await _db.Routes.FirstOrDefaultAsync(r => r.Id == routeId, ct);
        if (route is null) return OperationResult<string>.Fail("الخط غير موجود.", "not_found");
        var st = await _db.Stations.AsNoTracking().Where(s => s.Id == route.FromStationId || s.Id == route.ToStationId)
            .Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var from = st.FirstOrDefault(x => x.Id == route.FromStationId)?.Name ?? "";
        var to = st.FirstOrDefault(x => x.Id == route.ToStationId)?.Name ?? "";

        // مستخدم؟ أي رحلة غير ملغاة اسمها يحمل الموقفين.
        var used = from.Length > 0 && to.Length > 0 && await _db.Trips.AnyAsync(t =>
            t.Status != TripStatus.Cancelled && t.LineName.Contains(from) && t.LineName.Contains(to), ct);
        if (used)
        {
            route.IsActive = false;
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "تعطيل خط مسعّر", "Route", route.Id.ToString(), $"{from} ← {to} — مستخدم في رحلة، فُعطّل ولم يُحذف");
            await _db.SaveChangesAsync(ct);
            return OperationResult<string>.Ok("disabled");
        }
        _db.Routes.Remove(route);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "حذف خط مسعّر", "Route", routeId.ToString(), $"{from} ← {to} — غير مستخدم في أي رحلة سارية");
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok("deleted");
    }

    public async Task<OperationResult<Route>> SaveFaresAsync(Actor actor, int routeId, IReadOnlyDictionary<int, decimal> fares, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult<Route>.Fail("تعديل الأسعار من صلاحية المالك فقط.", "forbidden");
        var route = await _db.Routes.FirstOrDefaultAsync(r => r.Id == routeId, ct);
        if (route is null) return OperationResult<Route>.Fail("الخط غير موجود.", "not_found");

        var clean = fares.Where(kv => kv.Key > 0 && kv.Value > 0)
                         .ToDictionary(kv => kv.Key.ToString(), kv => decimal.Round(kv.Value, 2));
        route.FaresJson = clean.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(clean);
        _audit.Log(actor, "أسعار المحطات", "Route", route.Id.ToString(),
            clean.Count == 0 ? "أُفرغت أسعار المحطات" : $"حفظ أسعار {clean.Count} محطة");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Route>.Ok(route);
    }
}

public sealed record RouteView(int Id, string From, string To, decimal Fare, int Km, decimal Hours, bool IsActive, string? Group = null);
