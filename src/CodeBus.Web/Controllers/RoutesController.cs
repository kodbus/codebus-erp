using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>الخطوط بين المواقف.</summary>
[Authorize]
public class RoutesController : Controller
{
    private readonly RouteService _routes;
    private readonly CustomerService _customers;
    private readonly OfficeService _offices;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly AuditService _audit;

    public RoutesController(RouteService routes, CustomerService customers, OfficeService offices,
        CodeBus.Core.Data.CodeBusDbContext db, AuditService audit)
    {
        _routes = routes; _customers = customers; _offices = offices; _db = db; _audit = audit;
    }

    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(int? officeId, string? mode, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var effectiveOffice = actor.SeesAllOffices ? officeId : actor.OfficeId;
        var stations = await _customers.OrderedStationsAsync(ct);
        // استعلام واحد لكل الأنواع بدل ٣ استعلامات لكل محطة (كان يصل إلى ١٢٠ استعلامًا في الصفحة).
        var usage = new Dictionary<int, string>(await _customers.StationUsageMapAsync(ct));
        var routes = await _routes.ListAsync(effectiveOffice, ct);
        var raw = await _routes.RawListAsync(ct);
        var trips = await _db.Trips.AsNoTracking()
            .Where(t => t.Status != TripStatus.Cancelled)
            .Select(t => new { t.LineName, t.Id })
            .ToListAsync(ct);
        var routeTrips = new Dictionary<int, int>();
        foreach (var r in raw)
        {
            var from = stations.FirstOrDefault(x => x.Id == r.FromStationId)?.Name ?? "";
            var to = stations.FirstOrDefault(x => x.Id == r.ToStationId)?.Name ?? "";
            var line = from + " ← " + to;
            routeTrips[r.Id] = trips.Count(t => t.LineName == line);
        }
        // سعر مقترح: متوسط أسعار التذاكر المباعة على نفس الخط في آخر ٦٠ يومًا.
        var since = DateTime.UtcNow.AddDays(-90);
        var recentTrips = await _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= since)
            .Select(t => new { t.Id, t.LineName })
            .ToListAsync(ct);
        var lineOfTrip = recentTrips.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().LineName ?? "");
        var soldRows = await _db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Issued && t.Price > 0)
            .Select(t => new { t.TripId, t.Price })
            .ToListAsync(ct);
        var sold = soldRows.Where(x => lineOfTrip.ContainsKey(x.TripId))
            .Select(x => new { Line = lineOfTrip[x.TripId], x.Price }).ToList();
        // مطابقة متسامحة: تُهمَل المسافات وأشكال الأسهم والاتجاه، فالاسم في الرحلات قد يختلف في التنسيق عن اسم الخط.
        static string Norm(string? v) => new string((v ?? "").Where(ch => !char.IsWhiteSpace(ch) && ch != '←' && ch != '-' && ch != '→' && ch != '·' && ch != '/').ToArray());
        var byLine = new Dictionary<string, decimal>();
        foreach (var g in sold.GroupBy(x => Norm(x.Line)))
        {
            if (string.IsNullOrEmpty(g.Key)) continue;
            byLine[g.Key] = decimal.Round(g.Average(x => x.Price), 0);
        }
        var suggested = new Dictionary<int, decimal>();
        foreach (var rv in routes)
        {
            var key = Norm(rv.From) + Norm(rv.To);
            var rev = Norm(rv.To) + Norm(rv.From);
            if (byLine.TryGetValue(key, out var avg1) && avg1 > 0) suggested[rv.Id] = avg1;
            else if (byLine.TryGetValue(rev, out var avg2) && avg2 > 0) suggested[rv.Id] = avg2;
        }
        return View(new RoutesViewModel
        {
            SuggestedFare = suggested,
            Routes = routes,
            Stations = stations,
            Offices = await _offices.ListAsync(true, ct),
            OfficeId = effectiveOffice,
            CanManage = Permissions.Has(actor.Role, Capability.ManageOffices),
            CanEditStationMap = Permissions.Has(actor.Role, Capability.ManageUsers) || actor.Role is Role.Owner or Role.Manager or Role.Trainer,
            Governorates = await _customers.GovernoratesAsync(ct),
            StationGroups = stations.GroupBy(x => (x.Governorate ?? "أخرى").Trim()).ToList(),
            StationUsage = usage,
            RouteTrips = routeTrips,
            Mode = mode ?? "",
            TripsCount = trips.Count
        });
    }

    // ── إدارة المحطات (القديمة: stationForm · stMove · govList · تحديد متعدد) ────────────

    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StationAdd(string name, string? governorate, string? time, CancellationToken ct)
    {
        var result = await _customers.AddStationAsync(User.ToActor(Machine.Describe(HttpContext)), name, governorate, ct);
        if (result.Succeeded && !string.IsNullOrWhiteSpace(time))
            await _customers.UpdateStationAsync(User.ToActor(Machine.Describe(HttpContext)), result.Value!.Id, name, governorate, time, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُضيفت المحطة." : result.Error;
        return RedirectToAction(nameof(Index));
    }
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StationDelete(int id, CancellationToken ct)
    {
        var result = await _customers.DeactivateStationAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "أُبطلت المحطة: خرجت من القوائم وبقي سجلها ورحلاتها القديمة كما هي."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }


    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StationEdit(int id, string name, string? governorate, string? time, string? mapUrl, CancellationToken ct)
    {
        var result = await _customers.UpdateStationAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, governorate, time, ct, mapUrl);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تحديث المحطة." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageOffices)]


    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StationsBulkDelete(int[] ids, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var deleted = 0; var blocked = 0;
        foreach (var id in ids.Distinct())
        {
            var result = await _customers.DeleteStationAsync(actor, id, ct);
            if (result.Succeeded) deleted++; else blocked++;
        }
        TempData[deleted > 0 ? "Success" : "Error"] = deleted > 0
            ? $"أُبطلت {deleted} محطة (بقيت سجلاتها)" + (blocked > 0 ? $" وتعذّرت {blocked}" : "")
            : $"تعذّر إبطال المحطات المحددة ({blocked})";
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StationMove(int id, int direction, CancellationToken ct)
    {
        var result = await _customers.MoveStationAsync(User.ToActor(Machine.Describe(HttpContext)), id, direction, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        return RedirectToAction(nameof(Index), new { mode = "so" });
    }

    /// <summary>
    /// ترتيب المحطات القياسي (أمر المالك ٣٠ ديسمبر): يطبّق ترتيب خط السير كما في نسخة جوجل على أرقام
    /// المحطات — الصعيد أولًا ثم القاهرة — وهو ما يُحسب عليه تقاطع أجزاء الخط. لا يحذف محطة ولا يغيّر اسمها.
    /// </summary>
    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyStationOrder(CancellationToken ct)
    {
        var (updated, unlisted) = CodeBus.Core.Services.StationOrdering.ApplyCanonicalOrder(_db);
        _audit.Log(User.ToActor(Machine.Describe(HttpContext)), "ترتيب المحطات", "Station", "all",
            $"طُبّق ترتيب خط السير على المحطات — تغيّر ترتيب {updated} محطة · {unlisted} محطة غير مذكورة في القائمة وُضعت بعدها");
        TempData["Success"] = $"طُبّق ترتيب المحطات: تغيّر ترتيب {updated} محطة" + (unlisted > 0 ? $" · {unlisted} محطة غير مذكورة وُضعت بعد القائمة." : ".");
        return RedirectToAction(nameof(Index), new { mode = "so" });
    }

    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GovMove(string name, int direction, CancellationToken ct)
    {
        var result = await _customers.MoveGovernorateAsync(User.ToActor(Machine.Describe(HttpContext)), name, direction, ct);
        if (!result.Succeeded) TempData["Error"] = result.Error;
        return RedirectToAction(nameof(Index), new { mode = "go" });
    }

    /// <summary>تسعير الخطوط: سعر كل وجهة من محطة انطلاق واحدة (القديمة: fareMatrix).</summary>
    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FareMatrix(int fromStationId, Dictionary<int, decimal> fare, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var added = 0; var skipped = 0; var errors = 0;
        foreach (var pair in fare)
        {
            if (pair.Value <= 0 || pair.Key == fromStationId) continue;
            var result = await _routes.AddAsync(actor, fromStationId, pair.Key, pair.Value, 0, 0, null, ct);
            if (result.Succeeded) added++; else if (result.Code == "duplicate") skipped++; else errors++;
        }
        TempData[added > 0 || skipped > 0 ? "Success" : "Error"] =
            $"تم تسعير {added} وجهة" + (skipped > 0 ? $" · {skipped} مسعّرة بالفعل لم تتغير" : "") + (errors > 0 ? $" · {errors} تعذّرت" : "");
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int fromStationId, int toStationId, decimal fare, int km, decimal hours, int? officeId, CancellationToken ct)
    {
        var result = await _routes.AddAsync(User.ToActor(Machine.Describe(HttpContext)), fromStationId, toStationId, fare, km, hours, officeId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "أُضيف الخط." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>أمر المالك ١:٥٦ — تعديل خط مسعّر (المالك والمدير).</summary>
    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, int fromStationId, int toStationId, decimal fare, int km, decimal hours, string? group, CancellationToken ct)
    {
        var r = await _routes.UpdateAsync(User.ToActor(Machine.Describe(HttpContext)), id, fromStationId, toStationId, fare, km, hours, group, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded ? "حُفظ تعديل الخط." : r.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>حذف خط غير مستخدم، أو تعطيله إن كان مستخدمًا في رحلة سارية.</summary>
    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var r = await _routes.DeleteOrDisableAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value == "disabled" ? "الخط مستخدم في رحلة سارية — عُطّل ولم يُحذف." : "حُذف الخط.")
            : r.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>أسعار المحطات: سعر التذكرة من كل محطة إلى آخر الخط.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Fares(int? routeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var routes = await _routes.RawListAsync(ct);
        var current = routeId is null ? routes.FirstOrDefault() : routes.FirstOrDefault(r => r.Id == routeId) ?? routes.FirstOrDefault();
        var stations = await _customers.StationsAsync(ct);
        var lineStations = current is null
            ? new List<Station>()
            : CodeBus.Core.Services.RouteService.ParseStops(current)
                .Select(id => stations.FirstOrDefault(s => s.Id == id))
                .Where(s => s is not null).Select(s => s!).ToList();
        return View(new RouteFaresViewModel
        {
            Routes = routes,
            Current = current,
            LineStations = lineStations,
            Fares = current is null ? new Dictionary<int, decimal>() : CodeBus.Core.Services.RouteService.ParseFares(current),
            StationNames = stations.ToDictionary(x => x.Id, x => x.Name),
            CanManage = Permissions.Has(actor.Role, Capability.ManageOffices)
        });
    }

    /// <summary>حفظ أسعار المحطات لخط واحد.</summary>
    [RequireCapability(Capability.ManageOffices)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFares(int routeId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var fares = new Dictionary<int, decimal>();
        foreach (var key in Request.Form.Keys)
        {
            if (!key.StartsWith("fare_", StringComparison.Ordinal)) continue;
            if (!int.TryParse(key[5..], out var stationId)) continue;
            var raw = Request.Form[key].ToString();
            if (decimal.TryParse(raw, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0)
                fares[stationId] = value;
        }
        var result = await _routes.SaveFaresAsync(actor, routeId, fares, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (fares.Count == 0 ? "أُفرغت أسعار المحطات — البيع سيعود لسعر الرحلة." : $"حُفظت أسعار {fares.Count} محطة لهذا الخط.")
            : result.Error;
        return RedirectToAction(nameof(Fares), new { routeId });
    }

    /// <summary>
    /// إدخال مواعيد المحطات جماعيًا: جدول واحد لكل المحطات، حفظ واحد للكل.
    /// لا يُملأ موعد من عندنا: الخانة الفارغة تعني «بلا موعد»، والحفظ لا يمسّ إلا ما تغيّر.
    /// </summary>
    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StationTimes(int[] id, string[]? time, string[]? time2, string[]? time3, string[]? time4, string[]? time5, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var stations = await _customers.StationsAsync(ct);
        var changed = 0;
        for (var i = 0; i < (id?.Length ?? 0); i++)
        {
            var st = stations.FirstOrDefault(x => x.Id == id[i]);
            if (st is null) continue;
            var raw = i < (time?.Length ?? 0) ? (time![i] ?? string.Empty).Trim() : string.Empty;
            var normalized = string.IsNullOrWhiteSpace(raw) ? null : Fmt.NormalizeTime(raw);
            if (normalized is null && !string.IsNullOrWhiteSpace(raw)) continue; // صيغة غير صحيحة
            if (string.Equals(st.Time ?? string.Empty, normalized ?? string.Empty, StringComparison.Ordinal)) continue;
            var res = await _customers.UpdateStationAsync(actor, st.Id, st.Name, st.Governorate, normalized, ct, st.MapUrl);
            if (res.Succeeded) changed++;
            string? At(string[]? arr) { var raw2 = i < (arr?.Length ?? 0) ? (arr![i] ?? "").Trim() : ""; return string.IsNullOrWhiteSpace(raw2) ? null : Fmt.NormalizeTime(raw2); }
            var slotRes = await _customers.UpdateStationSlotsAsync(actor, st.Id, At(time2), At(time3), At(time4), At(time5), ct);
            if (slotRes.Succeeded) changed++;
        }
        TempData[changed > 0 ? "Success" : "Info"] = changed > 0
            ? $"حُفظت مواعيد {changed} محطة."
            : "لا تغيير — كل المواعيد كما هي.";
        return RedirectToAction(nameof(Index));
    }
}
