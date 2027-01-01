using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// البند ٣٩ — الكاشير بالباركود: خانة واحدة يمسح فيها الموظف كود التذكرة أو الرحلة أو رقم الفاتورة،
/// فيفتح صاحب الكود مباشرة. قراءة فقط: لا تبيع ولا تعدّل.
/// </summary>
[Authorize]
[RequireCapability(Capability.ViewTrips)]
public class ScanController : Controller
{
    /// <summary>أمر المالك ٣١ ديسمبر: الشاشة مخفيّة. إرجاعها = `ScreenSwitches.BarcodeCashier = true`.</summary>
    private IActionResult? HiddenIfDisabled()
        => ScreenSwitches.BarcodeCashier ? null : RedirectToAction("Search", "Tickets");

    private readonly BarcodeService _barcode;
    private readonly PartService _parts;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public ScanController(BarcodeService barcode, PartService parts, CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock)
    {
        _barcode = barcode;
        _parts = parts;
        _db = db;
        _clock = clock;
    }

    public IActionResult Index() => HiddenIfDisabled() ?? View();

    /// <summary>البند ٦٣: شاشة الصعود بالمسح من الموبايل — مفتوحة للمشرف على الهاتف.</summary>
    [HttpGet]
    public async Task<IActionResult> Board(string? code, CancellationToken ct)
    {
        var svc = new BoardingService(_db, _clock);
        // طلب المالك ٢٦ ديسمبر: رمز QR صار رابط صفحة خدمة الراكب؛ الماسح يستخرج منه رمز التذكرة،
        // ويبقى يقبل الرمز النصي القديم (التذاكر المطبوعة سابقًا).
        var raw = (code ?? "").Trim();
        if (raw.Contains("/Review/", StringComparison.OrdinalIgnoreCase))
        {
            var token = raw[(raw.LastIndexOf("/Review/", StringComparison.OrdinalIgnoreCase) + 8)..].Split('?', '#', '/')[0].Trim();
            var num = await _db.TripReviews.AsNoTracking().Where(r => r.Token == token).Select(r => r.TicketNumber).FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(num)) { code = num; raw = num!; }
        }
        ViewData["Code"] = code;
        if (!string.IsNullOrWhiteSpace(code))
        {
            var found = await svc.FindAsync(code, ct);
            ViewData["Found"] = found;
            if (found is null) TempData["Error"] = "لا تذكرة بهذا الكود.";
            else
            {
                ViewData["Recent"] = await svc.RecentAsync(found.TicketId, ct);
                // طلب المالك ٢٦ ديسمبر: موقع محطة الصعود من محطة التذكرة نفسها، واسم موظف الحجز واسم السائق للتقييم.
                var info = await _db.Tickets.AsNoTracking().Where(t => t.Id == found.TicketId)
                    .Select(t => new
                    {
                        t.BoardStationId,
                        t.IssuedByUserId,
                        IssuerName = _db.Users.Where(u => u.Id == t.IssuedByUserId).Select(u => u.FullName).FirstOrDefault(),
                        DriverId = t.Trip != null ? t.Trip.DriverId : null,
                        DriverName = t.Trip != null && t.Trip.Driver != null ? t.Trip.Driver.FullName : null,
                        TripId = t.TripId
                    }).FirstOrDefaultAsync(ct);
                if (info is not null)
                {
                    var st = info.BoardStationId is int sid
                        ? await _db.Stations.AsNoTracking().Where(x => x.Id == sid)
                            .Select(x => new { x.Name, x.MapUrl }).FirstOrDefaultAsync(ct)
                        : null;
                    ViewData["BoardStationName"] = st?.Name;
                    ViewData["BoardStationMap"] = st is null ? null : CustomerService.NormalizeMapUrl(st.MapUrl);
                    ViewData["IssuerName"] = info.IssuerName;
                    ViewData["DriverName"] = info.DriverName;
                    ViewData["RateTripId"] = info.TripId;
                    ViewData["DriverId"] = info.DriverId;
                    ViewData["IssuerId"] = info.IssuedByUserId;
                    // صفحة «خدمة الراكب» المنشورة: رابطها كما يفتحه رمز QR نفسه.
                    var review = await new ReviewService(_db, _clock).EnsureForTicketAsync(found.TicketId, ct);
                    ViewData["ReviewUrl"] = "/Review/" + review.Token;
                }
            }
        }
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BoardConfirm(int ticketId, string? code, string? back, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new BoardingService(_db, _clock).BoardAsync(ticketId, actor.UserName, ct);
        TempData[ok ? "Success" : "Error"] = message;
        // زر «تأكيد الصعود» في صفحة التذكرة يعود إلى التذكرة نفسها، وشاشة المسح تعود إلى المسح.
        if (!string.IsNullOrWhiteSpace(back) && Url.IsLocalUrl(back)) return Redirect(back!);
        return RedirectToAction(nameof(Board), new { code });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BoardUndo(int ticketId, string? reason, string? code, string? back, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var (ok, message) = await new BoardingService(_db, _clock).UndoAsync(ticketId, reason ?? "", actor.UserName, ct);
        TempData[ok ? "Success" : "Error"] = message;
        if (!string.IsNullOrWhiteSpace(back) && Url.IsLocalUrl(back)) return Redirect(back!);
        return RedirectToAction(nameof(Board), new { code });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Go(string? code, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        var clean = BarcodeService.Clean(code);
        if (clean.Length < 2)
        {
            TempData["Error"] = "امسح الكود أو اكتبه أولًا.";
            return RedirectToAction(nameof(Index));
        }
        var hit = await _barcode.LookupAsync(actor, clean, ct);
        if (hit is null)
        {
            TempData["Error"] = $"لا يوجد تذكرة ولا رحلة ولا فاتورة بالكود «{clean}». راجع الكود أو ابحث في الشاشات.";
            TempData["LastCode"] = clean;
            return RedirectToAction(nameof(Index));
        }
        TempData["Success"] = hit.Title;
        return Redirect(hit.Url);
    }

    /// <summary>البند ٤٦: فك ملصق الميزان حسب الصيغة التي يضبطها المستخدم — لا نُفترض صيغة من عندنا.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Scale(string? barcode, string? prefix, int codeDigits, int valueDigits, string? valueKind,
        string? hasCheck, CancellationToken ct)
    {
        var isWeight = valueKind != "price";
        if (ScaleBarcode.TryParse(barcode, prefix, codeDigits, valueDigits, isWeight, hasCheck == "1",
                out var parsed, out var error))
        {
            // البند ٤٦: نربط كود الملصق بصنف حقيقي في المخزن إن وُجد باركوده.
            var part = await _parts.FindByBarcodeAsync(parsed!.Code, ct);
            var who = part is null
                ? $"كود {parsed.Code} غير مسجَّل على أي صنف في المخزن"
                : $"{part.Name} (المتاح {part.Quantity})";
            var value = parsed.IsWeight ? $"الوزن {parsed.Value:0.###} كجم" : $"السعر {Fmt.Money(parsed.Value)}";
            TempData["Success"] = $"ملصق ميزان: {who} · {value} · الباركود {parsed.Raw}";
        }
        else
        {
            TempData["Error"] = "لم يُقرأ الملصق: " + error;
        }
        return RedirectToAction(nameof(Index));
    }
}
