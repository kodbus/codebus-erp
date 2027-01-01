using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>البند ٥٦: أجهزة البصمة واستيراد بصماتها إلى الحضور.</summary>
[Authorize]
[RequireCapability(Capability.ViewAdmin)]
public class FingerprintController : Controller
{
    private readonly FingerprintService _fp;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    public FingerprintController(FingerprintService fp, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _fp = fp; _db = db;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Devices"] = await _fp.ListAsync(ct);
        ViewData["Offices"] = OfficeOrdering.Sort(await _db.Offices.AsNoTracking().ToListAsync(ct));
        ViewData["ImportResult"] = TempData["ImportResult"] as string;
        return View();
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int id, string? name, string? model, string? serial, string? ip, int? port,
        int? officeId, string? note, CancellationToken ct)
    {
        var r = await _fp.SaveAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, model, serial, ip, port, officeId, note, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (id > 0 ? "حُفظ تعديل الجهاز." : "أُضيف الجهاز.") : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var r = await _fp.ToggleAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct);
        TempData[r.Succeeded ? "Success" : "Error"] = r.Succeeded
            ? (r.Value!.IsActive ? "أُعيد تفعيل الجهاز." : "أُوقف الجهاز.") : r.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequireCapability(Capability.ManageUsers)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Import(int? deviceId, string? text, CancellationToken ct)
    {
        var r = await _fp.ImportAsync(User.ToActor(Machine.Describe(HttpContext)), deviceId, text, ct);
        if (!r.Succeeded)
        {
            TempData["Error"] = r.Error;
            return RedirectToAction(nameof(Index));
        }
        var v = r.Value!;
        var msg = $"أُضيف {v.Added} · حُدِّث {v.Updated} · تُخطّي {v.Skipped}";
        if (v.Errors.Count > 0) msg += " — " + string.Join(" | ", v.Errors.Take(6));
        TempData["Success"] = "تم الاستيراد: " + msg;
        TempData["ImportResult"] = msg;
        return RedirectToAction(nameof(Index));
    }
}
