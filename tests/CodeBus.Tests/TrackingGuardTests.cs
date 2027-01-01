using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل حارس التتبّع (أفكار المالك الست، ٢٨ ديسمبر): «لم تتحرك» قبل الانطلاق بنصف ساعة،
/// تجاوز السرعة أثناء الرحلة، بطارية جهاز تحت ٢٠٪، والمسافة الفعلية من مسافة الجهاز (GPS).
/// تنبيهات فقط — لا تذاكر ولا تغيير حالة ولا كتابة في بيانات التشغيل، وتنبيه واحد لكل حالة في مدّته.
/// </summary>
public class TrackingGuardTests
{
    private static TrackingDevice Dev(int? speed, int? battery, bool online = true, double? mileageKm = null, DateTime? gps = null)
        => new()
        {
            Id = 1, Label = "باص 2729", Imei = "X", IsActive = true,
            SpeedKmh = speed, Battery = battery,
            DataStatus = online ? 2 : 1,
            MileageM = mileageKm is double k ? (long)(k * 1000) : null,
            GpsTimeUtc = gps
        };

    [Fact(DisplayName = "«لم تتحرك»: داخل النصف ساعة وواقفة ⇒ سبب، ومتحركة أو خارج النافذة ⇒ لا شيء")]
    public void NotMoved_Window_And_Motion()
    {
        var now = new DateTime(2026, 12, 28, 2, 0, 0, DateTimeKind.Utc);
        var dep = now.AddMinutes(20);

        // واقفة وجهازها متصل وآخر قراءة قبل ٤٠ دقيقة ⇒ تنبيه
        var r = TrackingGuardService.NotMovedReason(Dev(0, 80, true, null, now.AddMinutes(-40)), dep, now);
        Assert.NotNull(r);
        Assert.Contains("واقفة", r);

        // متحركة ⇒ لا تنبيه
        Assert.Null(TrackingGuardService.NotMovedReason(Dev(45, 80, true, null, now.AddMinutes(-1)), dep, now));

        // خارج نافذة النصف ساعة (الانطلاق بعد ساعتين) ⇒ لا تنبيه
        Assert.Null(TrackingGuardService.NotMovedReason(Dev(0, 80, true, null, now.AddMinutes(-40)), now.AddHours(2), now));

        // جهاز منقطع قبل الانطلاق ⇒ تنبيه
        var off = TrackingGuardService.NotMovedReason(Dev(0, 80, false, null, now.AddHours(-3)), dep, now);
        Assert.NotNull(off);
        Assert.Contains("منقطع", off);
    }

    [Fact(DisplayName = "السرعة والبطارية: الحد ١٠٠ كم/س و٢٠٪ — الحد نفسه لا ينبّه")]
    public void Speed_And_Battery_Thresholds()
    {
        Assert.Equal(101, TrackingGuardService.SpeedExceeded(Dev(101, 80)));
        Assert.Null(TrackingGuardService.SpeedExceeded(Dev(100, 80)));
        Assert.Null(TrackingGuardService.SpeedExceeded(Dev(null, 80)));

        Assert.Equal(19, TrackingGuardService.BatteryLow(Dev(0, 19)));
        Assert.Null(TrackingGuardService.BatteryLow(Dev(0, 20)));
        Assert.Null(TrackingGuardService.BatteryLow(Dev(0, null)));
    }

    [Fact(DisplayName = "المسافة الفعلية من مسافة الجهاز بعد قراءة البداية، ولا تُقدَّر بلا مسافة")]
    public void Actual_Distance()
    {
        Assert.Equal(20.5m, TrackingGuardService.ActualDistanceKm(Dev(0, 90, true, 120.5), 100));
        Assert.Null(TrackingGuardService.ActualDistanceKm(Dev(0, 90, true, null), 100));
        Assert.Null(TrackingGuardService.ActualDistanceKm(Dev(0, 90, true, 90), 100)); // أقل من البداية ⇒ لا رقم مخمَّن
    }

    [Fact(DisplayName = "التنبيه يُنشأ مرة واحدة ويُسجَّل في الجرس، والتشغيل التالي لا يكرره")]
    public async Task Check_Raises_Once_And_Deduplicates()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 2, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        await settings.EnsureTableAsync();
        var alerts = new AlertService(db, fx.Clock, settings);
        var svc = new TrackingGuardService(db, fx.Clock, settings, alerts);

        db.TrackingDevices.Add(new TrackingDevice { Label = "باص 732", Imei = "B1", IsActive = true, VehicleId = null, Battery = 5, DataStatus = 2 });
        await db.SaveChangesAsync();

        Assert.Equal(1, await svc.CheckAsync());
        Assert.Equal(1, await db.OwnerAlerts.CountAsync(n => n.Kind == "gps_battery"));
        Assert.Equal(0, await svc.CheckAsync());   // لا تكرار قبل ١٢ ساعة
    }
}
