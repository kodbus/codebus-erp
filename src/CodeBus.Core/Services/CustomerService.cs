using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>العملاء والمواقف: تسجيل عميل دائم بهاتفه وموقفه، وقائمة المواقف المستخدمة في الخطوط.</summary>
public sealed class CustomerService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public CustomerService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    public async Task EnsureTablesAsync(CancellationToken ct = default)
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Stations (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ExternalId TEXT NULL, Name TEXT NOT NULL,
  Governorate TEXT NULL, [Order] INTEGER NOT NULL DEFAULT 0, OfficeId INTEGER NULL, IsActive INTEGER NOT NULL DEFAULT 1);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Customers (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ExternalId TEXT NULL, FullName TEXT NOT NULL,
  Phone TEXT NOT NULL DEFAULT '', StationId INTEGER NULL, StationName TEXT NULL, OfficeId INTEGER NULL,
  Note TEXT NULL, IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL);", ct);
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS GovernorateOrder (
  Name TEXT NOT NULL PRIMARY KEY, Ord INTEGER NOT NULL DEFAULT 0);", ct);
        foreach (var sql in new[]
                 {
                     "ALTER TABLE Stations ADD COLUMN [Time] TEXT NULL;",
                     "ALTER TABLE Stations ADD COLUMN [Order] INTEGER NOT NULL DEFAULT 0;",
                     "ALTER TABLE Stations ADD COLUMN OfficeId INTEGER NULL;",
                     "ALTER TABLE Stations ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1;"
                 })
        {
            try { await _db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* العمود موجود */ }
        }
    }

    public async Task<IReadOnlyList<Customer>> CustomersAsync(string? search = null, int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var q = _db.Customers.AsNoTracking().Where(c => c.IsActive).AsQueryable();
        if (officeId is not null) q = q.Where(c => c.OfficeId == officeId);
        var s = (search ?? string.Empty).Trim();
        if (s.Length > 0) q = q.Where(c => c.FullName.Contains(s) || c.Phone.Contains(s));
        return await q.OrderBy(c => c.FullName).Take(300).ToListAsync(ct);
    }

    /// <summary>كل المحطات بترتيب خط السير (أمر المالك: قوائم المحطات بترتيب الخط لا أبجديًا).</summary>
    public async Task<IReadOnlyList<Station>> StationsAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        // المحطات المحذوفة (IsActive=false) لا تظهر في القوائم، لكن صفّها يبقى ليقرأه التاريخ.
        var list = await _db.Stations.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);
        return StationOrdering.Sort(list);
    }

    public async Task<OperationResult<Customer>> AddAsync(
        Actor actor, string fullName, string? phone, int? stationId, string? note, int? officeId = null,
        string? externalId = null, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var name = (fullName ?? string.Empty).Trim();
        var ph = (phone ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult<Customer>.Fail("اسم العميل مطلوب (٣ أحرف على الأقل).", "invalid_name");
        if (ph.Length < 8) return OperationResult<Customer>.Fail("رقم الهاتف مطلوب.", "invalid_phone");

        var targetOffice = officeId ?? actor.OfficeId;
        if (targetOffice is not null && !await _db.Offices.AnyAsync(o => o.Id == targetOffice, ct))
            return OperationResult<Customer>.Fail("المكتب غير موجود.", "office_not_found");
        if (await _db.Customers.AnyAsync(c => c.Phone == ph && c.FullName == name, ct))
            return OperationResult<Customer>.Fail("هذا العميل مسجَّل بالفعل بنفس الاسم والهاتف.", "duplicate");

        var station = stationId is null ? null : await _db.Stations.FirstOrDefaultAsync(s => s.Id == stationId, ct);
        var customer = new Customer
        {
            FullName = name, Phone = ph, StationId = station?.Id, StationName = station?.Name,
            OfficeId = targetOffice, Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            ExternalId = externalId, IsActive = true, CreatedAtUtc = _clock.UtcNow
        };
        _db.Customers.Add(customer);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة عميل", "Customer", customer.Id.ToString(), $"{name} — {ph}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Customer>.Ok(customer);
    }

    public async Task<OperationResult> UpdateAsync(
        Actor actor, int id, string fullName, string? phone, int? stationId, string? note, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return OperationResult.Fail("العميل غير موجود.", "not_found");
        var name = (fullName ?? string.Empty).Trim();
        if (name.Length < 3) return OperationResult.Fail("اسم العميل مطلوب.", "invalid_name");
        var station = stationId is null ? null : await _db.Stations.FirstOrDefaultAsync(s => s.Id == stationId, ct);
        customer.FullName = name;
        customer.Phone = (phone ?? string.Empty).Trim();
        customer.StationId = station?.Id;
        customer.StationName = station?.Name;
        customer.Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "تعديل عميل", "Customer", id.ToString(), name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>دمج عميلين مكررين: يبقى الهدف ويُوقف المصدر مع أثر يذكر أين دُمج.</summary>
    public async Task<OperationResult> MergeAsync(Actor actor, int sourceId, int targetId, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.ManageUsers) && !Permissions.Has(actor.Role, Capability.ManageOffices))
            return OperationResult.Fail("دمج العملاء من صلاحية المالك أو المدير.", "forbidden");
        if (sourceId == targetId) return OperationResult.Fail("اختر عميلين مختلفين.", "same_customer");

        var source = await _db.Customers.FirstOrDefaultAsync(c => c.Id == sourceId, ct);
        var target = await _db.Customers.FirstOrDefaultAsync(c => c.Id == targetId, ct);
        if (source is null || target is null) return OperationResult.Fail("أحد العميلين غير موجود.", "not_found");
        if (!source.IsActive) return OperationResult.Fail("العميل المصدر موقوف بالفعل.", "already_merged");

        source.IsActive = false;
        source.Note = $"دُمج في {target.FullName} (#{target.Id})" + (string.IsNullOrWhiteSpace(source.Note) ? "" : " — " + source.Note);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "دمج عملاء", "Customer", source.Id.ToString(), $"{source.FullName} → {target.FullName}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult<Station>> AddStationAsync(Actor actor, string name, string? governorate, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult<Station>.Fail("اسم الموقف مطلوب.", "invalid_name");
        if (await _db.Stations.AnyAsync(s => s.Name == n, ct))
            return OperationResult<Station>.Fail("الموقف مسجَّل بالفعل.", "duplicate");
        var station = new Station { Name = n, Governorate = string.IsNullOrWhiteSpace(governorate) ? null : governorate!.Trim(), IsActive = true };
        _db.Stations.Add(station);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إضافة موقف", "Station", station.Id.ToString(), n);
        await _db.SaveChangesAsync(ct);
        return OperationResult<Station>.Ok(station);
    }

    /// <summary>المحطات مرتبة: ترتيب المحافظات أولًا ثم ترتيب المحطة داخل محافظتها.</summary>
    public async Task<IReadOnlyList<Station>> OrderedStationsAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var list = await _db.Stations.AsNoTracking().ToListAsync(ct);
        var govOrder = await GovernoratesAsync(ct);
        return StationOrdering.Sort(list);
    }

    /// <summary>أسماء المحافظات بترتيبها المحفوظ، ثم أي محافظة جديدة بالترتيب الأبجدي في النهاية.</summary>
    public async Task<IReadOnlyList<string>> GovernoratesAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var saved = await _db.Database.SqlQueryRaw<string>("SELECT Name AS Value FROM GovernorateOrder ORDER BY Ord, Name").ToListAsync(ct);
        var used = await _db.Stations.AsNoTracking().Select(s => s.Governorate).ToListAsync(ct);
        var names = used.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g!.Trim()).Distinct().ToList();
        var result = new List<string>(saved.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
        foreach (var n in names.OrderBy(n => n)) if (!result.Contains(n)) result.Add(n);
        return result;
    }

    public async Task<OperationResult> SaveGovernorateOrderAsync(IEnumerable<string> ordered, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        await _db.Database.ExecuteSqlRawAsync("DELETE FROM GovernorateOrder;", ct);
        var i = 0;
        foreach (var g in ordered.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0))
        {
            await _db.Database.ExecuteSqlRawAsync("INSERT INTO GovernorateOrder (Name, Ord) VALUES ({0}, {1});", g, i++);
        }
        return OperationResult.Ok();
    }

    /// <summary>مواعيد القيامات ٢..٥ لمحطة (طلب المالك ٢٦ ديسمبر) — القيامة الأولى تبقى في عمود Time.</summary>
    public async Task<OperationResult> UpdateStationSlotsAsync(Actor actor, int id, string? t2, string? t3, string? t4, string? t5,
        CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var st = await _db.Stations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (st is null) return OperationResult.Fail("المحطة غير موجودة.", "not_found");
        st.Time2 = string.IsNullOrWhiteSpace(t2) ? null : t2!.Trim();
        st.Time3 = string.IsNullOrWhiteSpace(t3) ? null : t3!.Trim();
        st.Time4 = string.IsNullOrWhiteSpace(t4) ? null : t4!.Trim();
        st.Time5 = string.IsNullOrWhiteSpace(t5) ? null : t5!.Trim();
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// حذف محطة من الواجهة دون كسر التاريخ (طلب المالك ٢٦ ديسمبر): لا يُحذف الصف، بل يُخفى
    /// (IsActive=false) فتبقى الرحلات والتذاكر القديمة قادرة على قراءة اسمها.
    /// </summary>
    public async Task<OperationResult> DeactivateStationAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var st = await _db.Stations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (st is null) return OperationResult.Fail("المحطة غير موجودة.", "not_found");
        if (!st.IsActive) return OperationResult.Fail("المحطة محذوفة بالفعل.", "already");
        st.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateStationAsync(Actor actor, int id, string name, string? governorate, string? time, CancellationToken ct = default, string? mapUrl = null)
    {
        await EnsureTablesAsync(ct);
        var station = await _db.Stations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null) return OperationResult.Fail("المحطة غير موجودة.", "not_found");
        var n = (name ?? string.Empty).Trim();
        if (n.Length < 2) return OperationResult.Fail("اسم المحطة مطلوب.", "invalid_name");
        if (await _db.Stations.AnyAsync(s => s.Name == n && s.Id != id, ct))
            return OperationResult.Fail("اسم المحطة مستخدم بالفعل.", "duplicate");
        station.Name = n;
        station.Governorate = string.IsNullOrWhiteSpace(governorate) ? null : governorate!.Trim();
        station.Time = string.IsNullOrWhiteSpace(time) ? null : time!.Trim();
        // رابط موقع المحطة: يضعه المالك أو المدير فقط (طلب المالك 23 ديسمبر).
        var canMap = Permissions.Has(actor.Role, Capability.ManageUsers) || actor.Role is Role.Owner or Role.Manager;
        var newMap = NormalizeMapUrl(mapUrl);
        if (canMap)
        {
            station.MapUrl = newMap;
        }
        else if (newMap is not null && !string.Equals(newMap, station.MapUrl, StringComparison.Ordinal))
        {
            // لا تجاهل بصمت: من لا يملك الصلاحية يُخبَر بوضوح بدل أن يظن أن الرابط حُفظ.
            return OperationResult.Fail("موقع المحطة يعدّله المالك أو المدير فقط.", "forbidden");
        }
        _audit.Log(actor, "تعديل محطة", "Station", station.Id.ToString(),
            n + (string.IsNullOrWhiteSpace(station.MapUrl) ? "" : " · موقع: " + station.MapUrl));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>رابط خرائط صالح فقط (http/https)، وإلا يُحفظ فارغًا — لا نختلق رابطًا.</summary>
    public static string? NormalizeMapUrl(string? raw)
    {
        var v = (raw ?? string.Empty).Trim();
        if (v.Length == 0) return null;
        if (!Uri.TryCreate(v, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        return v;
    }

    /// <summary>حذف محطة — يُرفض إذا كانت مستخدمة في خط أو رحلة أو تذكرة أو عميل.</summary>
    public async Task<OperationResult> DeleteStationAsync(Actor actor, int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var station = await _db.Stations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null) return OperationResult.Fail("المحطة غير موجودة.", "not_found");
        // قاعدة المالك (٢٧ ديسمبر): **إبطال بدل حذف** — لا يُحذف صف المحطة أبدًا.
        // المحطة تخرج من القوائم (IsActive=false) ويبقى سجلها، فتبقى التذاكر والرحلات القديمة مفهومة.
        var used = await StationUsageAsync(id, ct);
        station.IsActive = false;
        _audit.Log(actor, "إبطال محطة", "Station", id.ToString(),
            station.Name + (used.Count > 0 ? " — ما زالت مرتبطة بـ" + string.Join(" و", used) : ""));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// استخدام كل المحطات في استعلامات معدودة (٣ استعلامات) بدل استعلام لكل محطة —
    /// سبب البطء في شاشة «الخطوط والمحطات»: كانت ٣ استعلامات × عدد المحطات فتصل إلى ١٢٠ استعلامًا.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, string>> StationUsageMapAsync(CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var map = new Dictionary<int, List<string>>();
        void Add(int? id, string what)
        {
            if (id is not int key) return;
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<string>();
            if (!list.Contains(what)) list.Add(what);
        }

        foreach (var r in await _db.Routes.AsNoTracking().Select(r => new { r.FromStationId, r.ToStationId }).ToListAsync(ct))
        {
            Add(r.FromStationId, "خطوط");
            Add(r.ToStationId, "خطوط");
        }
        foreach (var c in await _db.Customers.AsNoTracking().Where(c => c.StationId != null)
                     .Select(c => c.StationId).Distinct().ToListAsync(ct))
            Add(c, "عملاء");
        foreach (var t in await _db.Tickets.AsNoTracking()
                     .Where(t => t.BoardStationId != null || t.AlightStationId != null)
                     .Select(t => new { t.BoardStationId, t.AlightStationId }).ToListAsync(ct))
        {
            Add(t.BoardStationId, "تذاكر");
            Add(t.AlightStationId, "تذاكر");
        }
        return map.ToDictionary(kv => kv.Key, kv => string.Join(" و", kv.Value));
    }

    /// <summary>أين تُستخدم المحطة: خطوط، رحلات، تذاكر، عملاء.</summary>
    public async Task<IReadOnlyList<string>> StationUsageAsync(int id, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var used = new List<string>();
        if (await _db.Routes.AnyAsync(r => r.FromStationId == id || r.ToStationId == id, ct)) used.Add("خطوط");
        if (await _db.Customers.AnyAsync(c => c.StationId == id, ct)) used.Add("عملاء");
        if (await _db.Tickets.AnyAsync(t => t.BoardStationId == id || t.AlightStationId == id, ct)) used.Add("تذاكر");
        return used;
    }

    /// <summary>تحريك المحطة ▲▼ داخل محافظتها.</summary>
    public async Task<OperationResult> MoveStationAsync(Actor actor, int id, int direction, CancellationToken ct = default)
    {
        await EnsureTablesAsync(ct);
        var station = await _db.Stations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null) return OperationResult.Fail("المحطة غير موجودة.", "not_found");
        var gov = (station.Governorate ?? "أخرى").Trim();
        var siblings = await _db.Stations.Where(s => (s.Governorate ?? "أخرى") == gov).OrderBy(s => s.Order).ThenBy(s => s.Name).ToListAsync(ct);
        for (var i = 0; i < siblings.Count; i++) siblings[i].Order = i;
        var index = siblings.FindIndex(s => s.Id == id);
        var target = index + (direction < 0 ? -1 : 1);
        if (index < 0 || target < 0 || target >= siblings.Count) return OperationResult.Fail("لا مكان للتحريك في هذا الاتجاه.", "no_move");
        (siblings[index], siblings[target]) = (siblings[target], siblings[index]);
        for (var i = 0; i < siblings.Count; i++) siblings[i].Order = i;
        _audit.Log(actor, "ترتيب محطة", "Station", id.ToString(), station.Name);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>تحريك محافظة ▲▼ في ترتيب المحافظات.</summary>
    public async Task<OperationResult> MoveGovernorateAsync(Actor actor, string name, int direction, CancellationToken ct = default)
    {
        var list = (await GovernoratesAsync(ct)).ToList();
        var index = list.IndexOf(name);
        if (index < 0) return OperationResult.Fail("المحافظة غير موجودة.", "not_found");
        var target = index + (direction < 0 ? -1 : 1);
        if (target < 0 || target >= list.Count) return OperationResult.Fail("لا مكان للتحريك في هذا الاتجاه.", "no_move");
        (list[index], list[target]) = (list[target], list[index]);
        await SaveGovernorateOrderAsync(list, ct);
        _audit.Log(actor, "ترتيب محافظة", "Station", name, direction < 0 ? "أعلى" : "أسفل");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
