using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using CodeBus.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Controllers;

/// <summary>
/// تتبّع الحافلة: السائق يشارك موقع هاتفه لرحلة، ويُعرض آخر موقع على خريطة مفتوحة.
/// الموقع من هاتف السائق لا من جهاز في الحافلة، ويُعلَن قديمًا بعد خمس دقائق بلا تحديث.
/// </summary>
[Authorize]
[RequireCapability(Capability.ViewTrips)]
public class TrackingController : Controller
{
    private readonly TrackingService _tracking;
    private readonly TripService _trips;

    private readonly CodeBus.Core.Services.ETrackService _etrack;
    private readonly CodeBus.Core.Services.ETrackSettingsService _etrackSettings;
    private readonly CodeBus.Core.Data.CodeBusDbContext _db;

    // عكس الإحداثيات إلى اسم مكان (أمر المالك ٣٠ ديسمبر): Nominatim من OpenStreetMap، بلا مفتاح مدفوع.
    // حدود الخدمة: طلب واحد في الثانية كحد أقصى، ولا تجريف جماعي، وتُخزَّن النتائج. لذلك: بوابة تسمح بطلب واحد/ثانية،
    // وتخزين ١٠ دقائق لكل مربّع إحداثيات (٣ منازل عشرية ≈ ١٠٠ متر)، ومدينة/محافظة فقط بلا بلد.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, string Text)> PlaceCache = new();
    private static readonly SemaphoreSlim PlaceGate = new(1, 1);
    private static DateTime PlaceLastCall = DateTime.MinValue;

    [HttpGet]
    public async Task<IActionResult> Place(double lat, double lng, CancellationToken ct)
    {
        if (lat is < -90 or > 90 || lng is < -180 or > 180) return Json(new { place = "" });
        var key = Math.Round(lat, 3).ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
                + Math.Round(lng, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (PlaceCache.TryGetValue(key, out var hit) && (DateTime.UtcNow - hit.At).TotalMinutes < 10)
            return Json(new { place = hit.Text, cached = true });

        var text = "";
        try
        {
            await PlaceGate.WaitAsync(ct);
            try
            {
                var wait = 1100 - (DateTime.UtcNow - PlaceLastCall).TotalMilliseconds;
                if (wait > 0) await Task.Delay((int)wait, ct);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("CodeBus/1.0 (https://codebus.doasp.net)");
                var url = "https://nominatim.openstreetmap.org/reverse?format=jsonv2&accept-language=ar&zoom=16"
                        + "&lat=" + lat.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)
                        + "&lon=" + lng.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
                using var res = await http.GetAsync(url, ct);
                PlaceLastCall = DateTime.UtcNow;
                if (res.IsSuccessStatusCode)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("address", out var addr))
                    {
                        // الصيغة المطلوبة (أمر المالك ٣٠ ديسمبر): «الطريق أو المنطقة - المحافظة»، وبلا بلد.
                        // الأولوية: طريق ← حيّ/منطقة ← مدينة/قرية، ثم المحافظة دائمًا في الآخر.
                        string? Pick(params string[] keys)
                        {
                            foreach (var k in keys)
                                if (addr.TryGetProperty(k, out var v))
                                {
                                    var sv = v.GetString();
                                    if (!string.IsNullOrWhiteSpace(sv)) return sv!.Trim();
                                }
                            return null;
                        }
                        var first = Pick("road", "pedestrian", "suburb", "neighbourhood", "quarter", "hamlet", "city", "town", "village", "municipality", "county");
                        var gov = Pick("state", "state_district");
                        if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(gov)
                            && !string.Equals(first, gov, StringComparison.Ordinal))
                            text = first + " - " + gov;
                        else
                            text = first ?? gov ?? "";
                    }
                }
            }
            finally { PlaceGate.Release(); }
        }
        catch { text = ""; }

        PlaceCache[key] = (DateTime.UtcNow, text);
        return Json(new { place = text });
    }

    public TrackingController(TrackingService tracking, TripService trips, CodeBus.Core.Services.ETrackService etrack,
        CodeBus.Core.Services.ETrackSettingsService etrackSettings, CodeBus.Core.Data.CodeBusDbContext db)
    {
        _tracking = tracking;
        _trips = trips;
        _etrack = etrack;
        _etrackSettings = etrackSettings;
        _db = db;
    }

    /// <summary>
    /// بداية نافذة رحلات التتبّع بالتوقيت العالمي: من أول اليوم (بعد ١٠ صباحًا)،
    /// ومن أول اليوم السابق قبل ١٠ صباحًا — أي أن رحلات الأمس تبقى حتى ١٠:٠٠ ص.
    /// </summary>
    public static DateTime TrackingWindowStartUtc(DateTime cairoNow)
    {
        var startDate = cairoNow.Hour < 10 ? cairoNow.Date.AddDays(-1) : cairoNow.Date;
        // تواريخ النظام مخزَّنة بالتوقيت العالمي، وبداية اليوم القاهري = ناقص ساعتين.
        return DateTime.SpecifyKind(startDate.AddHours(-2), DateTimeKind.Utc);
    }

    public async Task<IActionResult> Index(int? tripId, CancellationToken ct)
    {
        var actor = User.ToActor(Machine.Describe(HttpContext));
        // قاعدة المالك (طلب الحاج محمود ٢٨ ديسمبر): رحلة اليوم تبقى ظاهرة في التتبّع حتى ١٠:٠٠ ص
        // من اليوم التالي — فلا تختفي عند منتصف الليل وسط متابعة الحافلة.
        var fromUtc = TrackingWindowStartUtc(Fmt.ToCairo(DateTime.UtcNow));
        var trips = await _trips.SearchAsync(new TripQuery { Take = 40, FromUtc = fromUtc }, actor, ct);
        var selected = trips.FirstOrDefault(t => t.Id == tripId) ?? trips.FirstOrDefault();
        TripLocation? location = selected is null ? null : await _tracking.GetAsync(actor, selected.Id, ct);

        // أمر المالك ٣٠ ديسمبر: اسم سائق الرحلة في بطاقة الباص على صفحة التتبع — كما هو مسجَّل،
        // وإن لم يكن للرحلة سائق مكتوب يظهر «بلا سائق مسجَّل». لا اسم مخترع.
        ViewData["TripDriverName"] = await _tracking.TripDriverNameAsync(selected?.DriverId, ct);

        // جهاز التتبّع المربوط بحافلة الرحلة: المصدر الأول للموقع (نفس محرّك eTrack).
        CodeBus.Core.Domain.TrackingDevice? device = null;
        var deviceState = "none";
        if (selected is not null && !string.IsNullOrWhiteSpace(selected.BusNumber))
        {
            var busNo = selected.BusNumber.Trim();
            device = (await _etrack.DevicesAsync(ct))
                .Where(d => d.IsActive && string.Equals((d.BusNumber ?? "").Trim(), busNo, StringComparison.Ordinal))
                .OrderByDescending(d => d.LastSyncUtc)
                .FirstOrDefault();
            if (device is not null)
                deviceState = device.GpsTimeUtc is not null && DateTime.UtcNow - device.GpsTimeUtc.Value <= TimeSpan.FromMinutes(30) ? "live" : "silent";
        }

        // تنبيه صمت الأجهزة (أمر المالك ٣٠ ديسمبر): رحلة داخل نافذتها وجهازها صامت أكثر من ٢٠ دقيقة.
        try
        {
            var allDevices = await _etrack.DevicesAsync(ct);
            ViewData["Silence"] = CodeBus.Core.Services.GpsSilence.Evaluate(trips, allDevices, DateTime.UtcNow);
        }
        catch { ViewData["Silence"] = new List<CodeBus.Core.Services.GpsSilence.Alert>(); }

        // أمر المالك ٢٨ ديسمبر: إن كان المصدر نفسه متوقفًا فالتشخيص «القراءة من المزوّد متوقفة» لا «الجهاز صامت».
        var provider = ETrackService.ProviderStatus(await _etrackSettings.GetAsync(ct), DateTime.UtcNow);
        if (provider.Down && device is not null) deviceState = "provider_down";

        return View(new TrackingViewModel
        {
            Trips = trips,
            Selected = selected,
            Location = location,
            State = _tracking.StateOf(location),
            Device = device,
            DeviceState = deviceState,
            ProviderDown = provider.Down,
            ProviderReason = provider.Reason,
            ProviderLastSyncUtc = provider.LastSuccessUtc
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(ShareLocationRequest model, CancellationToken ct)
    {
        var result = await _tracking.ShareAsync(User.ToActor(Machine.Describe(HttpContext)), model, ct);
        if (!result.Succeeded) return BadRequest(new { error = result.Error });
        return Json(new { ok = true, at = result.Value!.UpdatedAtUtc });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Stop(int tripId, CancellationToken ct)
    {
        var result = await _tracking.StopAsync(User.ToActor(Machine.Describe(HttpContext)), tripId, ct);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "تم إيقاف مشاركة الموقع." : result.Error;
        return RedirectToAction(nameof(Index), new { tripId });
    }
}
