using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تنبيه عتبة الزيت من مسافة جهاز التتبّع (قرار المالك ٢٧ ديسمبر: **تنبيه فقط، ولا تذكرة صيانة تلقائية**).
/// لا يُنشئ مستندًا ولا يكتب في بيانات المالك — سطر تنبيه في الجرس فقط، ويتكرر بعد كل ١٠٠٠ كم جديدة.
/// المسافة من الـGPS لا من عدّاد السيارة، وهذا مذكور في نص التنبيه.
/// </summary>
public class TrackingOilAlertService
{
    private const string LastAlertKeyPrefix = "tracking.oil.lastAlert.";
    private const int RepeatEveryKm = 1000;

    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly SettingsService _settings;
    private readonly AlertService _alerts;
    private readonly ETrackSettingsService _etrackSettings;

    public TrackingOilAlertService(CodeBusDbContext db, IAppClock clock, SettingsService settings,
        AlertService alerts, ETrackSettingsService etrackSettings)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _alerts = alerts;
        _etrackSettings = etrackSettings;
    }

    /// <summary>يفحص كل الأجهزة المفعّلة ويُنشئ تنبيهًا لكل حافلة بلغت العتبة. يعيد عدد التنبيهات الجديدة.</summary>
    public async Task<int> CheckAsync(CancellationToken ct = default)
    {
        var cfg = await _etrackSettings.GetAsync(ct);
        var threshold = cfg.OilThresholdKm;
        var devices = await _db.TrackingDevices.AsNoTracking()
            .Where(d => d.IsActive && d.VehicleId != null && d.MileageM != null && d.MileageM > 0)
            .ToListAsync(ct);
        if (devices.Count == 0) return 0;

        var raised = 0;
        foreach (var d in devices)
        {
            var km = Math.Round(d.MileageM!.Value / 1000.0, 1);
            var lastOil = await _db.BusMaintenances.AsNoTracking()
                .Where(m => m.BusId == d.VehicleId && m.VoidedAtUtc == null && m.Type.Contains("زيت") && m.OdometerKm != null)
                .OrderByDescending(m => m.Date)
                .Select(m => (int?)m.OdometerKm)
                .FirstOrDefaultAsync(ct);

            double since = lastOil is null ? km : Math.Max(0, km - lastOil.Value);
            if (since < threshold) continue;

            var key = LastAlertKeyPrefix + d.Id;
            var last = double.TryParse(await _settings.GetAsync(key, "", ct), out var lv) ? lv : 0;
            if (last > 0 && km - last < RepeatEveryKm) continue;

            var detail = lastOil is null
                ? $"لا توجد صيانة زيت مسجّلة لهذه الحافلة. مسافة الجهاز {km:0.#} كم (من الـGPS لا من عدّاد السيارة) وعتبتك {threshold} كم."
                : $"قطعت {since:0.#} كم منذ آخر صيانة زيت مسجّلة (آخر قراءة عدّاد {lastOil} كم · مسافة الجهاز {km:0.#} كم — من الـGPS لا من عدّاد السيارة). عتبتك {threshold} كم.";
            await _alerts.RaiseAsync("oil", $"حافلة بلغت عتبة الزيت — {d.Label}", detail,
                null, "TrackingDevice", d.Id.ToString(), ct);
            await _settings.SetAsync(key, km.ToString("0.#"), ct);
            raised++;
        }
        return raised;
    }
}
