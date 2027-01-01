using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// شاشة «السائقون» — نسخة القديمة (V.people, بطاقة drivers): رخصة القيادة، الأجر الافتراضي، عدد الرحلات،
/// مع نافذة إضافة/تعديل بنفس حقول القديمة.
/// </summary>
[Authorize]
public class DriversController : Controller
{
    private readonly FleetService _fleet;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly AuditService _audit;

    public DriversController(FleetService fleet, CodeBus.Core.Data.CodeBusDbContext db, AuditService audit)
    {
        _fleet = fleet;
        _db = db;
        _audit = audit;
    }

    public sealed record DriverRow(Driver Driver, int Trips, string OfficeName);

    [RequireCapability(Capability.ViewFleet)]
    public async Task<IActionResult> Index(CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var list = await _fleet.ListDriversAsync(actor, null, ct);
        var offices = await _db.Offices.AsNoTracking().Select(o => new { o.Id, o.Name }).ToListAsync(ct);
        var names = offices.ToDictionary(o => o.Id, o => o.Name);
        var ids = list.Select(d => d.Id).ToList();
        var counts = await _db.Trips.AsNoTracking()
            .Where(t => t.DriverId != null && ids.Contains(t.DriverId!.Value) && t.Status != TripStatus.Cancelled)
            .GroupBy(t => t.DriverId!.Value)
            .Select(g => new { DriverId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var byDriver = counts.ToDictionary(x => x.DriverId, x => x.Count);
        var rows = list.Select(d => new DriverRow(d, byDriver.TryGetValue(d.Id, out var n) ? n : 0,
            names.TryGetValue(d.OfficeId, out var on) ? on : "—")).ToList();
        ViewData["Offices"] = offices.Select(o => new KeyValuePair<int, string>(o.Id, o.Name)).ToList();
        ViewData["CanManage"] = Permissions.Has(actor.Role, Capability.ManageFleet);
        ViewData["IsOwner"] = actor.Role == Role.Owner;
        return View(rows);
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(CreateDriverRequest request, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _fleet.CreateDriverAsync(actor, request, ct);
        TempData[result.Succeeded ? "ok" : "err"] = result.Succeeded ? "تم حفظ السائق." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, CreateDriverRequest request, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var result = await _fleet.SaveDriverAsync(actor, id, request, ct);
        TempData[result.Succeeded ? "ok" : "err"] = result.Succeeded ? "تم تحديث السائق." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// إخفاء سائق من القوائم — أمر المالك ٢٩ ديسمبر (300921955): «دول ليس سواقين في الشركة».
    /// قاعدة المالك المقفولة في قاعدة البيانات تمنع حذف سجل Driver («لا حذف لمستندات المال والتشغيل —
    /// استخدم الإبطال»)، فالإجراء الصحيح تعطيل السجل (IsActive=false) فيُخفى من كل القوائم ويبقى تاريخه.
    /// للمالك وحده، ويُسجَّل في سجل التدقيق.
    /// </summary>
    [RequireCapability(Capability.ManageFleet)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Remove(int id, CancellationToken ct = default)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        if (actor.Role is not (Role.Owner or Role.Trainer))
        {
            TempData["err"] = "إخفاء السائق من صلاحية المالك وحده.";
            return RedirectToAction(nameof(Index));
        }
        var driver = await _db.Drivers.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (driver == null)
        {
            TempData["err"] = "السائق غير موجود.";
            return RedirectToAction(nameof(Index));
        }
        driver.IsActive = false;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إخفاء سائق", "Driver", driver.Id.ToString(), $"سائق {driver.FullName} - {driver.Phone}");
        TempData["ok"] = $"أُخفي السائق «{driver.FullName}» من كل القوائم. (البرنامج لا يحذف سجل سائق: قاعدة المالك «لا حذف لمستندات التشغيل — استخدم الإبطال».)";
        return RedirectToAction(nameof(Index));
    }
}
