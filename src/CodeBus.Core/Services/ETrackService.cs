using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// ربط أجهزة eTrack بالحافلات ومزامنة آخر موقع لكل جهاز (أمر المالك ٢٧ ديسمبر).
/// الربط بيد المالك وحده. القراءة من eTrack فقط — لا أوامر كتابة إلى الأجهزة.
/// </summary>
public class ETrackService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly ETrackSettingsService _settings;
    private readonly ETrackClient _client;
    private readonly ETrackInternalClient? _internal;

    /// <summary>يفحص عتبة الزيت بعد كل مزامنة ناجحة (تنبيه فقط — لا مستندات).</summary>
    public Func<CancellationToken, Task<int>>? AfterSyncOilCheck { get; set; }

    public ETrackService(CodeBusDbContext db, IAppClock clock, ETrackSettingsService settings, ETrackClient client, ETrackInternalClient? internalClient = null)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _client = client;
        _internal = internalClient;
    }

    public Task<List<TrackingDevice>> DevicesAsync(CancellationToken ct = default) =>
        _db.TrackingDevices.AsNoTracking().OrderBy(d => d.Label).ToListAsync(ct);

    public async Task<OperationResult<TrackingDevice>> LinkAsync(Actor actor, string imei, string label, string? busNumber, string? portalDeviceId = null, double? startOdometerKm = null, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<TrackingDevice>.Fail("ربط أجهزة التتبّع من صلاحية المالك فقط.", "forbidden");
        imei = (imei ?? "").Trim();
        if (imei.Length < 6 || !imei.All(char.IsDigit))
            return OperationResult<TrackingDevice>.Fail("رقم IMEI غير صحيح — أرقام فقط.", "invalid_imei");
        if (string.IsNullOrWhiteSpace(label))
            return OperationResult<TrackingDevice>.Fail("اكتب اسمًا للجهاز (مثل: باص 2729).", "invalid_label");

        var existing = await _db.TrackingDevices.FirstOrDefaultAsync(d => d.Imei == imei, ct);
        if (existing is null)
        {
            existing = new TrackingDevice { Imei = imei, LinkedAtUtc = _clock.UtcNow };
            _db.TrackingDevices.Add(existing);
        }
        existing.Label = label.Trim();
        existing.BusNumber = string.IsNullOrWhiteSpace(busNumber) ? null : busNumber.Trim();
        existing.PortalDeviceId = string.IsNullOrWhiteSpace(portalDeviceId) ? existing.PortalDeviceId : portalDeviceId.Trim();
        if (startOdometerKm is > 0) existing.StartOdometerKm = startOdometerKm;
        existing.IsActive = true;
        existing.LinkedBy = actor.UserName;
        if (existing.LinkedAtUtc == default) existing.LinkedAtUtc = _clock.UtcNow;

        var bus = existing.BusNumber is null ? null
            : await _db.Buses.FirstOrDefaultAsync(b => b.Number == existing.BusNumber, ct);
        existing.VehicleId = bus?.Id;

        await _db.SaveChangesAsync(ct);
        return OperationResult<TrackingDevice>.Ok(existing);
    }

    public async Task<OperationResult> UnlinkAsync(Actor actor, int id, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult.Fail("إلغاء الربط من صلاحية المالك فقط.", "forbidden");
        var row = await _db.TrackingDevices.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (row is null) return OperationResult.Fail("الجهاز غير موجود.", "not_found");
        row.IsActive = false;   // إبطال لا حذف (قاعدة المالك)
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// مزامنة واحدة: توكن (يُجدَّد كل ٩٠ دقيقة) ثم /api/track لكل الأجهزة المفعّلة.
    /// تُرجع عدد الأجهزة المحدَّثة. خطأ 10007 يُوقف ويُحفظ كما هو — لا إعادة محاولة صامتة.
    /// </summary>
    /// <summary>
    /// المزامنة: الـAPI الرسمي أولًا، وإن رُفض أو فشل يُقرأ من واجهة الموقع الداخلية.
    /// إن فشل الاثنان تُحفظ الحالتان بنصّهما وتُطبَّق التهدئة — لا محاولات متكررة.
    /// </summary>
    public async Task<OperationResult<int>> SyncAsync(CancellationToken ct = default)
    {
        var cfg0 = await _settings.GetAsync(ct);
        // كلمة المرور المحفوظة تكفي للتجديد الذاتي، فلا معنى لإبقاء مفتاح يدوي منتهٍ يسبقها.
        if (cfg0.HasPassword && cfg0.HasManualToken)
        {
            await _settings.ClearManualTokenAsync(ct);
            cfg0 = await _settings.GetAsync(ct);
        }
        // توكن جاهز بلا كلمة مرور: لا معنى لمحاولة الـAPI الرسمي (يحتاج كلمة المرور) — الداخلي مباشرة.
        if (cfg0.HasManualToken && !cfg0.HasPassword)
        {
            var only = await SyncInternalAsync(cfg0, ct);
            if (!only.Succeeded) await _settings.MarkSyncAsync(null, $"داخلي: {only.Error}", ct);
            return only;
        }
        var official = await SyncOfficialAsync(ct);
        if (official.Succeeded) return official;

        var cfg = await _settings.GetAsync(ct);
        if (_internal is not null && cfg.HasPassword && !string.IsNullOrWhiteSpace(cfg.Account))
        {
            var inner = await SyncInternalAsync(cfg, ct);
            if (inner.Succeeded) return inner;
            await _settings.MarkSyncAsync(null, $"رسمي: {official.Error} || داخلي: {inner.Error}", ct);
            await _settings.PauseAsync(TimeSpan.FromHours(6), ct);
            return OperationResult<int>.Fail($"الرسمي: {official.Error} — الداخلي: {inner.Error}", "both_failed");
        }
        if (official.Code == "permission") await _settings.PauseAsync(TimeSpan.FromHours(6), ct);
        return official;
    }

    /// <summary>القراءة من واجهة موقع المزوّد الداخلية (GET فقط، بلا أي أمر كتابة).</summary>
    private async Task<OperationResult<int>> SyncInternalAsync(ETrackConfig cfg, CancellationToken ct)
    {
        // التوكن اليدوي يُستخدم فقط إن لم تكن هناك كلمة مرور محفوظة (أمر المالك ٣٠ ديسمبر:
        // «أريد أن يجدّد أوتوماتيك بلا تدخل مني ولا منك»). وجود كلمة المرور يعني دخولًا تلقائيًّا دائمًا،
        // فلا يبقى المفتاح اليدوي المنتهي حجر عثرة أمام التجديد الذاتي.
        var manual = cfg.HasPassword ? null : await _settings.GetManualTokenAsync(ct);
        if (!string.IsNullOrWhiteSpace(manual))
        {
            var r2 = await SyncInternalWithTokenAsync(cfg, manual!, ct);
            if (!r2.Succeeded && r2.Code == "internal_auth")
                return OperationResult<int>.Fail("مفتاح الجلسة (token) لم يُقبل — انتهت صلاحيته؟ جدّده من متصفح eTrack وألصقه في خانة «مفتاح الجلسة (token)».", "internal_token_expired");
            return r2;
        }

        var password = await _settings.GetPasswordAsync(ct);
        if (password is null) return OperationResult<int>.Fail("تعذّر فكّ تشفير كلمة المرور.", "bad_secret");

        var (token, expiry) = await _settings.GetInternalTokenAsync(ct);
        var needLogin = token is null || expiry is null || expiry.Value <= _clock.UtcNow.AddMinutes(10);
        if (!needLogin)
        {
            // تجديد ذاتي: توكن محفوظ رفضه المزوّد ⇒ يُهمل ويُدخل من جديد بكلمة المرور بدل مطالبة المالك.
            var probe = await SyncInternalWithTokenAsync(cfg, token!, ct);
            if (probe.Succeeded || probe.Code != "internal_auth") return probe;
            await _settings.SaveInternalTokenAsync("", _clock.UtcNow.AddDays(-1), ct);
        }

        var login = await _internal!.LoginAsync(cfg.Account, password, ct);
        if (!login.Succeeded)
            return OperationResult<int>.Fail($"دخول الواجهة الداخلية: {login.Error} — تشخيص: {_internal.LastDiagnostic}", "internal_login");
        token = login.Value!;
        await _settings.SaveInternalTokenAsync(token, _clock.UtcNow.AddDays(25), ct);   // كوكي المزوّد نحو ٣٠ يومًا
        return await SyncInternalWithTokenAsync(cfg, token!, ct);
    }

    /// <summary>قراءة المواقع بترميز جاهز (توكن) — تُستخدم للتوكن اليدوي ولتوكن الدخول.</summary>
    private async Task<OperationResult<int>> SyncInternalWithTokenAsync(ETrackConfig cfg, string token, CancellationToken ct)
    {
        var devices = await _db.TrackingDevices.Where(d => d.IsActive).ToListAsync(ct);
        if (devices.Count == 0) return OperationResult<int>.Ok(0);

        var monitor = await _internal!.MonitorAsync(token, cfg.CustomerId, ct);
        await _settings.SetDiagAsync($"المسار: {(_internal.LastDiagnostic?.Contains("monitor") == true ? "الواجهة الداخلية" : "—")} · {(cfg.HasManualToken ? "توكن يدوي" : "دخول بكلمة المرور")} · {_internal.LastDiagnostic}", ct);
        if (!monitor.Succeeded) return OperationResult<int>.Fail($"مواقع الواجهة الداخلية: {monitor.Error}", "internal_auth");

        var now = _clock.UtcNow;
        var byId = monitor.Value!.GroupBy(p => p.DeviceId).ToDictionary(g => g.Key, g => g.First());
        // «المسافة منذ بدء التتبع» = مجموع ما عدّه المزوّد من أول يوم + عدّاد البداية إن كتبه المالك.
        var since = devices.Select(x => x.LinkedAtUtc).DefaultIfEmpty(now.AddDays(-90)).Min();
        if (since > now.AddDays(-90)) since = now.AddDays(-90);
        // المزوّد يرفض النوافذ الواسعة (errorcode 10006) — نجرّب من الأوسع إلى الأضيق حتى تنجح واحدة.
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var start = monthStart < since ? monthStart : since;
        if (start > now.AddDays(-2)) start = now.AddDays(-2);
        var windows = new[] { start, now.AddDays(-7), now.AddDays(-2), now.AddDays(-1) };
        ETrackResult<Dictionary<string, double>> runstat = ETrackResult<Dictionary<string, double>>.Fail(-1, "لم تُقرأ");
        foreach (var w in windows)
        {
            runstat = await _internal.CustomerRunstatAsync(token, cfg.CustomerId, w.Date, now, ct);
            if (runstat.Succeeded) break;
        }
        var periodKm = runstat.Succeeded ? runstat.Value! : new Dictionary<string, double>();
        // «اليوم» قراءة منفصلة بنافذة قصيرة — لا يُخلط بمجموع الفترة.
        var todayRes = await _internal.CustomerRunstatAsync(token, cfg.CustomerId, now.Date.AddDays(-1), now, ct);
        var todayKm = todayRes.Succeeded ? todayRes.Value! : new Dictionary<string, double>();
        await _settings.SetDiagAsync($"المسار: الواجهة الداخلية · {(cfg.HasManualToken ? "توكن يدوي" : "دخول بكلمة المرور")} · {_internal.LastDiagnostic}", ct);

        var updated = 0;
        foreach (var d in devices)
        {
            if (d.PortalDeviceId is null || !byId.TryGetValue(d.PortalDeviceId, out var p)) continue;
            d.Latitude = p.Latitude;
            d.Longitude = p.Longitude;
            d.SpeedKmh = p.SpeedKmh;
            d.Course = p.Course;
            d.AccStatus = p.AccStatus;
            d.Battery = ParsePercent(p.BatteryText);
            d.GpsTimeUtc = p.GpsTimeUtc;
            d.FuelLiters = p.FuelText;
            if (todayKm.TryGetValue(d.PortalDeviceId, out var kmToday)) d.TodayMileageM = (long)Math.Round(kmToday * 1000);
            if (periodKm.TryGetValue(d.PortalDeviceId, out var kmPeriod) || d.StartOdometerKm is > 0)
                d.MileageM = (long)Math.Round(((periodKm.TryGetValue(d.PortalDeviceId, out var kp) ? kp : 0) + (d.StartOdometerKm ?? 0)) * 1000);
            d.LiveStatus = DeriveStatus(p.SpeedKmh, p.AccStatus, p.GpsTimeUtc, now);
            // المسافة الكلية إن سمّاها المزوّد في خريطة key (وإلا تبقى كما هي بلا تخمين).
            if (double.TryParse(p.MileageText, out var totalKm) && totalKm > 0) d.MileageM = (long)Math.Round(totalKm * 1000);
            d.LastSyncUtc = now;
            d.LastError = null;
            updated++;
        }
        await _db.SaveChangesAsync(ct);
        // فكرة المالك ٥: عيّنة موقع للتوقفات — تُكتب فقط عند تحرّك يستحق أو مرور ٣ دقائق، فلا تتضخّم البيانات.
        await SamplePositionsAsync(devices, now, ct);
        if (updated == 0)
        {
            var seen = string.Join("،", byId.Keys.Take(10));
            var linked = string.Join("،", devices.Where(x => !string.IsNullOrWhiteSpace(x.PortalDeviceId)).Select(x => x.PortalDeviceId).Take(10));
            await _settings.MarkSyncAsync(now, $"قرأنا {monitor.Value!.Count} سجلًا ولم يطابق أيها الأجهزة المربوطة — معرّفات المزوّد: [{seen}] · معرّفاتنا: [{linked}]", ct);
            return OperationResult<int>.Ok(0);
        }
        await _settings.MarkSyncAsync(now, null, ct);
        await _settings.ClearPauseAsync(ct);   // نجاح المزامنة يرفع إيقاف الصلاحية السابق
        if (AfterSyncOilCheck is not null) await AfterSyncOilCheck(ct);
        return OperationResult<int>.Ok(updated);
    }

    /// <summary>
    /// حالة المصدر نفسه (أمر المالك ٢٨ ديسمبر): إن توقفت قراءتنا من المزوّد فلا يجوز أن نقول «الجهاز صامت» —
    /// لا نعرف حالة الجهاز أصلًا. متوقف إن: خطأ مزامنة قائم، أو آخر مزامنة ناجحة أقدم من ١٥ دقيقة، أو الربط موقوف.
    /// </summary>
    public sealed record ProviderState(bool Down, string? Reason, DateTime? LastSuccessUtc, int MinutesSinceSync);

    public static ProviderState ProviderStatus(ETrackConfig cfg, DateTime nowUtc)
    {
        var last = cfg.LastSyncUtc;
        var age = last is null ? int.MaxValue : (int)Math.Max(0, (nowUtc - last.Value).TotalMinutes);
        var err = (cfg.LastError ?? "").Trim();
        if (cfg.Paused)
            return new ProviderState(true, string.IsNullOrWhiteSpace(err) ? "الربط موقوف مؤقتًا بعد خطأ صلاحية من المزوّد." : err, last, age);
        if (err.Length > 0)
            return new ProviderState(true, err, last, age);
        if (last is null)
            return new ProviderState(true, "لم تنجح أي مزامنة مع المزوّد بعد.", null, age);
        if (age > 15)
            return new ProviderState(true, $"آخر مزامنة ناجحة أقدم من ١٥ دقيقة ({age} دقيقة).", last, age);
        return new ProviderState(false, null, last, age);
    }

    /// <summary>الحالة من السرعة وحالة المحرك وحداثة الإشارة — لا من حقل online وحده.</summary>
    public static string DeriveStatus(int? speedKmh, int? accStatus, DateTime? gpsTimeUtc, DateTime nowUtc)
    {
        if (gpsTimeUtc is null || nowUtc - gpsTimeUtc.Value > TimeSpan.FromMinutes(30)) return "منقطع";
        if (speedKmh is > 3) return "متحرك";
        return accStatus == 1 ? "واقف والمحرك شغّال" : "واقف";
    }

    private static int? ParsePercent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var v) ? v : null;
    }

    private async Task<OperationResult<int>> SyncOfficialAsync(CancellationToken ct)
    {
        var cfg = await _settings.GetAsync(ct);
        if (!cfg.Enabled) return OperationResult<int>.Fail("ربط eTrack غير مفعّل.", "disabled");
        if (!cfg.HasPassword) return OperationResult<int>.Fail("كلمة مرور eTrack غير محفوظة.", "no_password");
        if (cfg.Paused) return OperationResult<int>.Fail("موقوف مؤقتًا بعد خطأ صلاحية من eTrack — لا محاولة اتصال الآن.", "paused");

        var devices = await _db.TrackingDevices.Where(d => d.IsActive).ToListAsync(ct);
        if (devices.Count == 0) return OperationResult<int>.Ok(0);

        var password = await _settings.GetPasswordAsync(ct);
        if (password is null) return OperationResult<int>.Fail("تعذّر فكّ تشفير كلمة المرور — أعد حفظها.", "bad_secret");

        var (token, expiry) = await _settings.GetTokenAsync(ct);
        if (token is null || expiry is null || expiry.Value <= _clock.UtcNow.AddMinutes(10))
        {
            var auth = await _client.AuthorizeAsync(cfg.Account, password, ct);
            if (!auth.Succeeded)
            {
                await _settings.MarkSyncAsync(null, $"authorization {auth.Code}: {auth.Error}", ct);
                if (auth.IsPermissionError) await _settings.PauseAsync(TimeSpan.FromHours(6), ct);
                return OperationResult<int>.Fail($"تعذّر التوكن من eTrack ({auth.Code}): {auth.Error}", auth.IsPermissionError ? "permission" : "auth_failed");
            }
            token = auth.Value!;
            await _settings.SaveTokenAsync(token, _clock.UtcNow.AddMinutes(90), ct);
        }

        var track = await _client.TrackAsync(token, devices.Select(d => d.Imei), ct);
        if (!track.Succeeded)
        {
            await _settings.MarkSyncAsync(null, $"track {track.Code}: {track.Error}", ct);
            return OperationResult<int>.Fail($"تعذّرت قراءة المواقع ({track.Code}): {track.Error}", track.IsPermissionError ? "permission" : "track_failed");
        }

        var now = _clock.UtcNow;
        var byImei = track.Value!.GroupBy(p => p.Imei).ToDictionary(g => g.Key, g => g.First());
        var updated = 0;
        foreach (var d in devices)
        {
            if (!byImei.TryGetValue(d.Imei, out var p)) continue;
            d.Latitude = p.Latitude;
            d.Longitude = p.Longitude;
            d.SpeedKmh = p.SpeedKmh;
            d.Course = p.Course;
            d.AccStatus = p.AccStatus;
            d.Battery = p.Battery;
            d.DataStatus = p.DataStatus;
            d.MileageM = p.MileageM;
            d.TodayMileageM = p.TodayMileageM;
            d.FuelLiters = p.FuelLiters;
            d.GpsTimeUtc = p.GpsTimeUtc ?? p.HeartTimeUtc;
            d.LastSyncUtc = now;
            d.LastError = null;
            updated++;
        }
        await _db.SaveChangesAsync(ct);
        await _settings.MarkSyncAsync(now, null, ct);
        if (AfterSyncOilCheck is not null) await AfterSyncOilCheck(ct);
        return OperationResult<int>.Ok(updated);
    }
    /// <summary>يحفظ عيّنة موقع لكل جهاز متحرك أو كل ٣ دقائق على الأقل — أساس تقرير التوقفات.</summary>
    private async Task SamplePositionsAsync(IReadOnlyList<TrackingDevice> devices, DateTime now, CancellationToken ct)
    {
        var ids = devices.Select(d => d.Id).ToList();
        var last = await _db.TrackingPositions.AsNoTracking()
            .Where(p => ids.Contains(p.DeviceId))
            .GroupBy(p => p.DeviceId)
            .Select(g => new { DeviceId = g.Key, At = g.Max(x => x.AtUtc), Lat = g.OrderByDescending(x => x.AtUtc).Select(x => x.Lat).First(), Lon = g.OrderByDescending(x => x.AtUtc).Select(x => x.Lon).First() })
            .ToListAsync(ct);
        var byId = last.ToDictionary(x => x.DeviceId);

        foreach (var d in devices)
        {
            if (d.Latitude is not double lat || d.Longitude is not double lon) continue;
            // أمر المالك ٢٨ ديسمبر: لا عيّنة إلا بنقطة جديدة فعلية من المزوّد.
            // العيّنة المتكررة كل دورة كانت تُحسب «توقفًا» وهميًا لحافلة منقطعة منذ أيام.
            if (d.GpsTimeUtc is not DateTime gps) continue;
            byId.TryGetValue(d.Id, out var prev);
            if (prev is not null && gps <= prev.At) continue;      // لا أحدث من آخر نقطة محفوظة
            var due = prev is null
                      || now - prev.At >= TimeSpan.FromMinutes(3)
                      || TrackingStopService.Meters(prev.Lat, prev.Lon, lat, lon) >= 150;
            if (!due) continue;
            _db.TrackingPositions.Add(new TrackingPosition { DeviceId = d.Id, AtUtc = gps, Lat = lat, Lon = lon, SpeedKmh = d.SpeedKmh });
        }
        await _db.SaveChangesAsync(ct);
    }

}
