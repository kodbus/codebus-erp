using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// «فحص ما قبل الإقلاع» (طلب المالك ٢٦ ديسمبر): يملؤه السائق أو المشرف من الهاتف قبل الرحلة.
/// **لا يمنع إقلاع الرحلة ولا يوقف البيع** — يوثّق وينبّه فقط، ولا يُحذف فحص أبدًا.
/// </summary>
[Authorize]
public class PreTripController : Controller
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;

    public PreTripController(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
    }

    private PreTripCheckService Svc() => new(_db, _clock, _audit);

    /// <summary>الشاشة الرئيسية: اختيار رحلة اليوم ثم نموذج الفحص، وبجانبه سجل الحافلة.</summary>
    [RequireCapability(Capability.ViewTrips)]
    public async Task<IActionResult> Index(int? tripId, int? busId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var officeId = actor.SeesAllOffices ? (int?)null : actor.OfficeId;
        var from = _clock.UtcNow.AddHours(-6);
        var tripsQuery = _db.Trips.AsNoTracking()
            .Where(t => t.DepartureAtUtc >= from && t.Status != TripStatus.Cancelled);
        if (officeId is int oid) tripsQuery = tripsQuery.Where(t => t.OfficeId == oid);
        var trips = await tripsQuery.OrderBy(t => t.DepartureAtUtc).Take(60).ToListAsync(ct);

        var trip = tripId is int id ? trips.FirstOrDefault(t => t.Id == id) ?? await _db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) : trips.FirstOrDefault();
        var check = trip is null ? null : await Svc().DraftForTripAsync(trip.Id, ct);
        var theBusId = busId ?? trip?.BusId ?? 0;
        var bus = theBusId > 0 ? await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == theBusId, ct) : null;

        ViewData["Trips"] = trips;
        ViewData["Trip"] = trip;
        ViewData["Bus"] = bus;
        ViewData["Check"] = check;
        ViewData["LastCheck"] = bus is null ? null : await Svc().LastForBusAsync(bus.Id, ct);
        ViewData["LastIssues"] = bus is null
            ? Array.Empty<(DateTime AtUtc, string Label, string Status, string? Note, string? By)>()
            : await Svc().LastIssuesAsync(bus.Id, 3, ct);
        ViewData["Catalog"] = PreTripCheckService.Catalog;
        return View();
    }

    /// <summary>حفظ الفحص — لا يُعلَّم مكتملًا حتى تُملأ كل البنود، والملاحظة/التالف يُنبّه ويطلب صيانة.</summary>
    [RequireCapability(Capability.ViewTrips)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(int tripId, int busId, string? checkedByName,
        IFormCollection form, IFormFile? photo, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var items = PreTripCheckService.All
            .Select(c => new PreTripCheckService.ItemInput(c.Key, form["item_" + c.Key], form["note_" + c.Key]))
            .Where(i => !string.IsNullOrWhiteSpace(i.Status))
            .ToList();
        var dir = Path.Combine(AppContext.BaseDirectory, "App_Data", "pretrip");
        Directory.CreateDirectory(dir);

        // صورة لكل بند من البنود الخمسة المصوّرة (أمر المالك ٢٨ ديسمبر).
        var itemPhotos = new Dictionary<string, string>();
        foreach (var c in PreTripCheckService.PhotoCatalog)
        {
            var f = form.Files["photo_" + c.Key];
            if (f is null || f.Length == 0 || f.Length > 8 * 1024 * 1024) continue;
            var ext = Path.GetExtension(f.FileName);
            if (string.IsNullOrWhiteSpace(ext) || ext.Length > 6) ext = ".jpg";
            var name = $"item-{c.Key}-trip{tripId}-{_clock.UtcNow:yyyyMMddHHmmss}{ext}";
            await using var fs = System.IO.File.Create(Path.Combine(dir, name));
            await f.CopyToAsync(fs, ct);
            itemPhotos[c.Key] = "pretrip/" + name;
        }

        // توقيع من فحص من جواله: يُرسل صورة PNG مرسومة على الشاشة ويُحفظ ملفًّا مع الفحص.
        string? signaturePath = null;
        var sig = form["signatureData"].ToString();
        if (!string.IsNullOrWhiteSpace(sig) && sig.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var bytes = Convert.FromBase64String(sig.Substring("data:image/png;base64,".Length));
                if (bytes.Length is > 200 and <= 2 * 1024 * 1024)
                {
                    var sname = $"sign-trip{tripId}-{_clock.UtcNow:yyyyMMddHHmmss}.png";
                    await System.IO.File.WriteAllBytesAsync(Path.Combine(dir, sname), bytes, ct);
                    signaturePath = "pretrip/" + sname;
                }
            }
            catch (FormatException) { /* توقيع غير صالح: يُحفظ الفحص بلا توقيع ويبقى ناقصًا */ }
        }
        // صورة الفحص (الدفعة ب): تُحفظ على القرص ويُخزَّن مسارها مع الفحص — بلا صورة يبقى الفحص ناقصًا في التقرير.
        string? photoPath = null;
        if (photo is not null && photo.Length > 0 && photo.Length <= 8 * 1024 * 1024)
        {
            var ext = Path.GetExtension(photo.FileName);
            if (string.IsNullOrWhiteSpace(ext) || ext.Length > 6) ext = ".jpg";
            var name = $"trip{tripId}-{_clock.UtcNow:yyyyMMddHHmmss}{ext}";
            await using var fs = System.IO.File.Create(Path.Combine(dir, name));
            await photo.CopyToAsync(fs, ct);
            photoPath = "pretrip/" + name;
        }
        var result = await Svc().SaveAsync(actor, tripId, busId, checkedByName, photoPath, items, itemPhotos, signaturePath, ct);
        TempData[result.Ok ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Index), new { tripId, busId });
    }
}
