using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBus.Web.Controllers;

/// <summary>بند ٧ و٨: لوحة إشعارات المالك والتقرير الليلي — داخل البرنامج فقط.</summary>
[Authorize]
public class NotificationsController : Controller
{
    private readonly NotificationService _notifications;
    private readonly NightlyReportService _nightly;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public NotificationsController(NotificationService notifications, NightlyReportService nightly,
        CodeBus.Core.Data.CodeBusDbContext db)
    {
        _notifications = notifications;
        _nightly = nightly;
        _db = db;
    }

    /// <summary>نطاق المستخدم الحالي: المالك يرى الكل، والمدير أحداث مكاتبه فقط.</summary>
    private NotificationService.Scope CurrentScope()
        => NotificationService.Scope.For(User.ToRole() ?? Role.BookingClerk, User.ToOfficeScope(), User.ToOfficeId());

    [RequireCapability(Capability.ViewDashboard)]
    public async Task<IActionResult> Index(string? kind, CancellationToken ct)
    {
        var scope = CurrentScope();
        ViewData["Kind"] = kind;
        ViewData["Kinds"] = NotificationService.Kinds;
        ViewData["ScopeAll"] = scope.All;
        ViewData["ScopeOffices"] = scope.OfficeIds;
        ViewData["Unread"] = await _notifications.UnreadCountAsync(scope, ct);
        // أمر المالك ٢٨ ديسمبر: كل تنبيه يسمّي مكتبه بجواره.
        ViewData["OfficeNames"] = await _db.Offices.AsNoTracking()
            .Select(o => new { o.Id, o.Name }).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var rows = await _notifications.RecentAsync(scope, 200, kind, ct);
        // فحص البرنامج ٢٩ ديسمبر: تنبيهات تشير إلى رحلات محذوفة كانت تعطي زرًّا يقود إلى 404.
        // يُعرض الزر معطّلًا مع سبب، ولا يُحذف ولا يُخفى.
        var refIds = rows.Where(n => n.RefType == "trip" && n.RefId is int).Select(n => n.RefId!.Value).Distinct().ToList();
        ViewData["AliveTrips"] = refIds.Count == 0
            ? new HashSet<int>()
            : (await _db.Trips.AsNoTracking().Where(t => refIds.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        return View(rows);
    }

    [RequireCapability(Capability.ViewDashboard)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(int id, CancellationToken ct)
    {
        await _notifications.MarkReadAsync(id, ct);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>التقرير الليلي: يُبنى لليوم ويُخزَّن، ويُعرض هنا.</summary>
    [RequireCapability(Capability.ViewDashboard)]
    public async Task<IActionResult> Nightly(string? day, CancellationToken ct)
    {
        DateTime? target = DateTime.TryParse(day, out var d) ? d.Date : null;
        var scope = CurrentScope();
        ViewData["ScopeAll"] = scope.All;
        var report = await _nightly.BuildAsync(target, scope.All ? null : scope.OfficeIds, ct);
        return View(report);
    }

    [RequireCapability(Capability.ViewDashboard)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveNightly(CancellationToken ct)
    {
        var scope = CurrentScope();
        if (!scope.All)
        {
            // المدير يحفظ تقرير مكاتبه فقط، ولا يكتب تقرير الشركة كله.
            foreach (var officeId in scope.OfficeIds)
            {
                var r = await _nightly.BuildAsync(null, new[] { officeId }, ct);
                await _notifications.RaiseAsync("nightly", $"تقرير يوم {Fmt.Date(r.DayCairo)}", r.Text, officeId, ct);
            }
            TempData["Success"] = $"حُفظ تقرير {Fmt.Date(Fmt.ToCairo(DateTime.UtcNow))} لمكاتبك في اللوحة.";
            return RedirectToAction(nameof(Index), new { kind = "nightly" });
        }
        var report = await _nightly.BuildAndStoreAsync(null, ct);
        TempData["Success"] = $"حُفظ تقرير {Fmt.Date(report.DayCairo)} في لوحة الإشعارات.";
        return RedirectToAction(nameof(Index), new { kind = "nightly" });
    }
}
