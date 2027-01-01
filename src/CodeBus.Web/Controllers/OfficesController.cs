using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

[Authorize]
[RequireCapability(Capability.ManageOffices)]
public class OfficesController : Controller
{
    private readonly OfficeService _offices;
    private readonly ReadOnlyModeService _readOnly;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly CodeBus.Core.Services.AuditService _audit;

    public OfficesController(OfficeService offices, ReadOnlyModeService readOnly,
        CodeBus.Core.Data.CodeBusDbContext db, CodeBus.Core.Services.AuditService audit)
    {
        _offices = offices;
        _readOnly = readOnly;
        _db = db;
        _audit = audit;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // وضع القراءة فقط التلقائي (البند ٣): حالة كل مكتب تُعرض هنا، والفتح بيد المالك من هنا.
        var active = await _readOnly.ActiveAsync(ct);
        ViewData["ReadOnly"] = active.ToDictionary(r => r.OfficeId);
        ViewData["ReadOnlyHistory"] = await _readOnly.RecentAsync(20, ct);
        return View(await _offices.ListAsync(false, ct));
    }

    /// <summary>
    /// فتح البيع على مكتب أُغلق تلقائيًا: للمالك وحده وبسبب مكتوب، وكل فتح مسجَّل في سجل التدقيق.
    /// لا يُغيّر أي مبلغ ولا يحذف سطرًا — يفتح البيع فقط.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReleaseReadOnly(int id, string? reason, CancellationToken ct)
    {
        var result = await _readOnly.ReleaseAsync(User.ToActor(Machine.Describe(HttpContext)), id, reason, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? $"فُتح البيع على مكتب {result.Value!.OfficeName} — والسبب مسجَّل باسمك."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>حذف مكتب فارغ — للمالك وحده (أمر المالك ٣١ ديسمبر). لا يُحذف مكتب عليه أثر.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var result = await _offices.DeleteAsync(User.ToActor(Machine.Describe(HttpContext)), id, ct, deleteUsers: true);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "حُذف المكتب مع حساباته، وسُجّل الحذف في سجل التغييرات."
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public IActionResult Create() => View(new CreateOfficeRequest());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateOfficeRequest model, CancellationToken ct)
    {
        var result = await _offices.CreateAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error);
            return View(model);
        }
        TempData["Success"] = $"تم إنشاء مكتب {result.Value!.Name} برمز {result.Value.Code}.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, string name, string? phone, string? address, string? group,
        string? latitude, string? longitude, string? mapUrl, string? walletNumber, string? instaPayAddress,
        bool regeneratePayToken, CancellationToken ct)
    {
        // رقم المكتب: نفس تحقق أرقام مصر (قرار المالك ٣١ ديسمبر) — لا يُحفظ رقم غير صحيح.
        if (ShipmentService.PhoneError(phone, "رقم المكتب") is string phoneErr)
        {
            TempData["Error"] = phoneErr;
            return RedirectToAction(nameof(Index));
        }
        var result = await _offices.UpdateAsync(User.ToActor(Machine.Describe(HttpContext)), id, name, phone, address, ct, group,
            latitude, longitude, mapUrl, walletNumber, instaPayAddress, regeneratePayToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم تعديل بيانات المكتب." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// باركود الدفع (QR) ورابط الدفع لكل مكتب (أمر المالك ٤:١٠ ص) — المالك فقط، وكل تغيير في سجل التدقيق.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageOffices)]
    public async Task<IActionResult> UpdatePayExtras(int id, IFormFile? qr, bool removeQr, string? payLinkUrl, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (office is null) return NotFound();
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data", "pay-qr");
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, $"office-{id}.img");
        if (removeQr)
        {
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            office.HasPayQr = false;
            TempData["Success"] = "حُذف باركود المكتب.";
        }
        else if (qr is not null && qr.Length > 0)
        {
            var ext = System.IO.Path.GetExtension(qr.FileName).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
            {
                TempData["Error"] = "صيغة الصورة غير مدعومة — PNG أو JPG.";
                return RedirectToAction(nameof(Index));
            }
            if (qr.Length > 3 * 1024 * 1024)
            {
                TempData["Error"] = "الصورة كبيرة — الحد ٣ م.ب.";
                return RedirectToAction(nameof(Index));
            }
            await using (var fs = System.IO.File.Create(path)) await qr.CopyToAsync(fs, ct);
            office.HasPayQr = true;
            TempData["Success"] = "حُفظ باركود المكتب.";
        }
        var link = string.IsNullOrWhiteSpace(payLinkUrl) ? null : payLinkUrl!.Trim();
        if (link is not null && !link.StartsWith("http", StringComparison.OrdinalIgnoreCase)) link = "https://" + link;
        office.PayLinkUrl = link;
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "باركود/رابط دفع مكتب", "Office", office.Id.ToString(),
            $"{office.Name}: باركود {(office.HasPayQr == true ? "مرفوع" : "غير مرفوع")} — رابط {(office.PayLinkUrl ?? "—")}");
        await _db.SaveChangesAsync(ct);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePay(int id, string? walletNumber, string? instaPayAddress, string? instaPayLink, bool regeneratePayToken,
        string? vodafoneQrUrl, CancellationToken ct)
    {
        var result = await _offices.UpdatePayAsync(User.ToActor(Machine.Describe(HttpContext)), id, walletNumber, instaPayAddress, instaPayLink, regeneratePayToken, ct, vodafoneQrUrl);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم حفظ بيانات الدفع." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(int id, bool active, CancellationToken ct)
    {
        var result = await _offices.SetActiveAsync(User.ToActor(Machine.Describe(HttpContext)), id, active, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? (active ? "تم تنشيط المكتب." : "تم إغلاق المكتب.")
            : result.Error;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// عنوان كاميرات المكتب (أمر المالك ٣٠ ديسمبر): يُحرَّر من شاشة المكتب ويُترك فارغًا الآن.
    /// لا يفتح شيئًا بنفسه؛ الزر في الشاشة يفتحه إن وُجد ويقول صريحًا إن لم يوجد.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireCapability(Capability.ManageOffices)]
    public async Task<IActionResult> SaveCameras(int id, string? camerasUrl, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await _offices.SaveCamerasAsync(actor, id, camerasUrl, ct);
        TempData[ok ? "Success" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}
