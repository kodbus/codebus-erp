using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// حارس التتبّع (أفكار المالك الست، ٢٨ ديسمبر): تنبيهات فقط في الجرس — لا تذاكر ولا خصومات ولا تغيير حالة.
/// ١) «لم تتحرك» قبل الانطلاق بنصف ساعة · ٢) تجاوز السرعة أثناء الرحلة مع اسم السائق ·
/// ٥) بطارية جهاز التتبّع تحت ٢٠٪ · والمسافة الفعلية تُقرأ من مسافة الجهاز (GPS) لا من عدّاد السيارة.
/// القرارات المحفوظة في الإعدادات تمنع تكرار التنبيه نفسه كل مزامنة.
/// </summary>
public sealed class TrackingGuardService
{
    public const int NotMovedMinutesBefore = 30;
    public const int SpeedLimitKmh = 100;
    public const int BatteryThreshold = 20;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;
    private readonly AlertService _alerts;

    public TrackingGuardService(CodeBusDbContext db, IAppClock clock, SettingsService settings, AlertService alerts)
    {
        _db = db; _clock = clock; _settings = settings; _alerts = alerts;
    }

    /// <summary>«لم تتحرك»: رحلة على وشك الانطلاق والحافلة واقفة. يعيد سببًا نصيًا أو null.</summary>
    public static string? NotMovedReason(TrackingDevice d, DateTime departureUtc, DateTime nowUtc, int minutesBefore = NotMovedMinutesBefore)
    {
        var minutesLeft = (departureUtc - nowUtc).TotalMinutes;
        if (minutesLeft < 0 || minutesLeft > minutesBefore) return null;   // ليست على وشك الانطلاق
        if (!d.IsOnline) return $"الجهاز منقطع ({d.Label}) — لا قراءة حديثة قبل الانطلاق";
        if (d.SpeedKmh is > 0) return null;                                 // تتحرك، لا تنبيه
        var age = d.GpsTimeUtc is DateTime g ? (nowUtc - g).TotalMinutes : double.MaxValue;
        return $"الحافلة واقفة منذ {age:0} دقيقة وآخر قراءة {age:0} دقيقة مضت — الانطلاق بعد {minutesLeft:0} دقيقة";
    }

    /// <summary>تجاوز السرعة أثناء الرحلة. يعيد السرعة أو null.</summary>
    public static int? SpeedExceeded(TrackingDevice d, int limit = SpeedLimitKmh)
        => d.SpeedKmh is int s && s > limit ? s : (int?)null;

    /// <summary>بطارية منخفضة. يعيد النسبة أو null.</summary>
    public static int? BatteryLow(TrackingDevice d, int threshold = BatteryThreshold)
        => d.Battery is int b && b < threshold ? b : (int?)null;

    /// <summary>المسافة الفعلية من مسافة الجهاز (GPS) بعد طرح قراءة البداية — لا تُقدَّر بلا قراءتين.</summary>
    public static decimal? ActualDistanceKm(TrackingDevice d, double? startKm)
    {
        if (d.MileageKm is not double now) return null;
        var start = startKm ?? d.StartOdometerKm ?? 0;
        var delta = now - start;
        return delta > 0 ? Math.Round((decimal)delta, 1) : (decimal?)null;
    }

    /// <summary>يفحص كل الأجهزة المفعّلة ويُنشئ التنبيهات المستحقة. يعيد عدد التنبيهات الجديدة.</summary>
    public async Task<int> CheckAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        // البطارية تُفحص لكل جهاز مفعّل ولو لم يُربط بحافلة بعد؛ تنبيهات الرحلات تحتاج ربطًا.
        var devices = await _db.TrackingDevices.AsNoTracking()
            .Where(d => d.IsActive).ToListAsync(ct);
        if (devices.Count == 0) return 0;

        var raised = 0;

        // ٥) البطارية — تنبيه مرة واحدة كل ١٢ ساعة لكل جهاز
        foreach (var d in devices)
        {
            var low = BatteryLow(d);
            if (low is not int pct) continue;
            if (!await ShouldRaiseAsync($"guard.battery.{d.Id}", now, TimeSpan.FromHours(12), ct)) continue;
            await _alerts.RaiseAsync("gps_battery", $"بطارية جهاز التتبّع {pct}٪ — {d.Label}",
                $"بطارية الجهاز نزلت إلى {pct}٪ (الحد {BatteryThreshold}٪). يُفحص الشحن أو التوصيل قبل أن ينقطع التتبّع.",
                null, "TrackingDevice", d.Id.ToString(), ct);
            await MarkRaisedAsync($"guard.battery.{d.Id}", now, ct);
            raised++;
        }

        // ٢) السرعة أثناء الرحلة — تنبيه مرة كل ٣٠ دقيقة لكل جهاز
        var vehicleIds = devices.Where(d => d.VehicleId != null).Select(d => d.VehicleId!.Value).Distinct().ToList();
        var running = await _db.Trips.AsNoTracking()
            .Where(t => t.BusId != null && vehicleIds.Contains(t.BusId.Value) && t.Status == TripStatus.Departed)
            .Select(t => new { t.Id, t.Code, BusId = t.BusId!.Value, t.DriverId, t.LineName })
            .ToListAsync(ct);
        foreach (var trip in running)
        {
            var d = devices.FirstOrDefault(x => x.VehicleId == trip.BusId);
            if (d is null) continue;
            if (SpeedExceeded(d) is not int speed) continue;
            if (!await ShouldRaiseAsync($"guard.speed.{d.Id}", now, TimeSpan.FromMinutes(30), ct)) continue;
            var driver = trip.DriverId is int did
                ? await _db.Drivers.AsNoTracking().Where(x => x.Id == did).Select(x => x.FullName).FirstOrDefaultAsync(ct)
                : null;
            await _alerts.RaiseAsync("gps_speed", $"تجاوز سرعة — {d.Label}",
                $"السرعة الآن {speed} كم/س (الحد {SpeedLimitKmh}) في رحلة {trip.Code} — {trip.LineName} · السائق: {driver ?? "غير مسجَّل"}.",
                null, "Trip", trip.Id.ToString(), ct);
            await MarkRaisedAsync($"guard.speed.{d.Id}", now, ct);
            raised++;
        }

        // ١) «لم تتحرك» قبل الانطلاق بنصف ساعة — مرة واحدة لكل رحلة
        var soon = await _db.Trips.AsNoTracking()
            .Where(t => t.BusId != null && vehicleIds.Contains(t.BusId.Value) && t.Status == TripStatus.Scheduled
                        && t.DepartureAtUtc > now && t.DepartureAtUtc <= now.AddMinutes(NotMovedMinutesBefore))
            .Select(t => new { t.Id, t.Code, BusId = t.BusId!.Value, t.LineName, t.DepartureAtUtc })
            .ToListAsync(ct);
        foreach (var trip in soon)
        {
            var d = devices.FirstOrDefault(x => x.VehicleId == trip.BusId);
            if (d is null) continue;
            var reason = NotMovedReason(d, trip.DepartureAtUtc, now);
            if (reason is null) continue;
            if (!await ShouldRaiseAsync($"guard.notmoved.{trip.Id}", now, TimeSpan.FromHours(6), ct)) continue;
            await _alerts.RaiseAsync("gps_notmoved", $"لم تتحرك قبل الانطلاق — {d.Label}",
                $"{reason}. الرحلة {trip.Code} — {trip.LineName}.", null, "Trip", trip.Id.ToString(), ct);
            await MarkRaisedAsync($"guard.notmoved.{trip.Id}", now, ct);
            raised++;
        }

        return raised;
    }

    private async Task<bool> ShouldRaiseAsync(string key, DateTime now, TimeSpan gap, CancellationToken ct)
    {
        var raw = await _settings.GetAsync(key, "", ct);
        if (!DateTime.TryParse(raw, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var last)) return true;
        return now - last >= gap;
    }

    private Task MarkRaisedAsync(string key, DateTime now, CancellationToken ct)
        => _settings.SetAsync(key, now.ToString("o"), ct);
}
