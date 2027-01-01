using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// شاشة الصلاحيات: جدول بالمستخدمين ودورهم ومكاتبهم وتجاوزاتهم، وتفتح الصف فتعدّل.
/// التعديل للمالك وحده، والملك ثابت لا يُمسّ.
/// </summary>
[Authorize]
public class PermissionsController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly AuditService _audit;
    private readonly IAppClock _clock;

    public PermissionsController(CodeBusDbContext db, AuditService audit, IAppClock clock)
    {
        _db = db; _audit = audit; _clock = clock;
    }

    [RequireCapability(Capability.ManageUsers)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        ViewData["IsOwner"] = actor.Role == Role.Owner;
        ViewData["Offices"] = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct)).Select(o => new { o.Id, o.Name }).ToList();
        ViewData["Capabilities"] = Enum.GetValues<Capability>()
            .Select(c => new { Key = c.ToString(), Label = CapabilityLabel(c) }).ToList();
        var scopes = await _db.Users.AsNoTracking().Select(u => new { u.Id, u.OfficeScope, u.PermOverrides }).ToListAsync(ct);
        ViewData["Raw"] = scopes.ToDictionary(x => x.Id, x => new { x.OfficeScope, x.PermOverrides });
        // عطب ٢٨ ديسمبر: قاموسان بسيطان (نصّان) لتعلّم المربّعات بالمحفوظ فعلًا؛ القاموس المجهول النوع لا يُقرأ في العرض.
        ViewData["OverridesById"] = scopes.ToDictionary(x => x.Id, x => x.PermOverrides ?? string.Empty);
        ViewData["ScopeById"] = scopes.ToDictionary(x => x.Id, x => x.OfficeScope ?? string.Empty);
        ViewData["Users"] = await _db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName, u.UserName }).ToListAsync(ct);
        ViewData["Drivers"] = await _db.Drivers.AsNoTracking().OrderBy(d => d.FullName)
            .Select(d => new { d.Id, d.FullName, d.UserId }).ToListAsync(ct);
        ViewData["SupervisorsList"] = await _db.Supervisors.AsNoTracking().OrderBy(s => s.FullName)
            .Select(s => new { s.Id, s.FullName, s.UserId }).ToListAsync(ct);
        return View(await new PermissionService(_db, _audit, _clock).ListAsync(ct));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int userId, string? officeScope, string[]? grants, string[]? denies, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new PermissionService(_db, _audit, _clock)
            .SaveAsync(actor, userId, officeScope, string.Join(",", grants ?? Array.Empty<string>()), string.Join(",", denies ?? Array.Empty<string>()), ct);
        TempData[r.Ok ? "Success" : "Error"] = r.Message;
        return RedirectToAction(nameof(Index));
    }

    [RequireCapability(Capability.ManageUsers)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LinkAccount(string kind, int recordId, int? userId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var r = await new PermissionService(_db, _audit, _clock).LinkAccountAsync(actor, kind, recordId, userId, ct);
        TempData[r.Ok ? "Success" : "Error"] = r.Message;
        return RedirectToAction(nameof(Index));
    }

    public static string CapabilityLabel(Capability c) => c switch
    {
        Capability.ViewDashboard => "لوحة البداية",
        Capability.ViewTrips => "عرض الرحلات",
        Capability.CreateTrip => "إنشاء رحلة",
        Capability.ChangeTripStatus => "تغيير حالة الرحلة",
        Capability.ViewTickets => "عرض التذاكر",
        Capability.BookTicket => "إصدار تذكرة",
        Capability.CancelTicket => "إلغاء تذكرة",
        Capability.ViewTreasury => "رؤية الأرقام المالية",
        Capability.AddTreasuryEntry => "إضافة حركة خزينة",
        Capability.ViewAudit => "سجل التدقيق",
        Capability.ManageUsers => "إدارة المستخدمين",
        Capability.ViewFleet => "عرض الأسطول",
        Capability.ManageFleet => "إدارة الأسطول",
        Capability.ManageOffices => "إدارة المكاتب",
        Capability.ViewCameras => "الكاميرات والبث المباشر",
        Capability.ManageMaintenance => "مسؤول الصيانة (شاشات الصيانة فقط)",
        _ => c.ToString()
    };
}
