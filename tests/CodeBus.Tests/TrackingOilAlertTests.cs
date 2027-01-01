using System.Text;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ١٨ من منظومة الصيانة (قرار المالك ٢٧ ديسمبر): عتبة الزيت تُحسب من مسافة جهاز التتبّع
/// (GPS) لا من عدّاد السيارة، وتُنشئ تنبيهًا فقط — بلا تذكرة صيانة تلقائية، وتتكرر بعد ١٠٠٠ كم جديدة.
/// </summary>
public class TrackingOilAlertTests
{
    private sealed class FakeBox : ISecretBox
    {
        public string Protect(string plain) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        public string? Unprotect(string c) => c.StartsWith("enc:") ? Encoding.UTF8.GetString(Convert.FromBase64String(c[4..])) : null;
    }

    [Fact(DisplayName = "١٨: التنبيه عند العتبة من مسافة الجهاز، ولا تكرار قبل ١٠٠٠ كم، وبلا تذكرة صيانة")]
    public async Task Oil_Threshold_From_Tracking_Distance()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var settings = new SettingsService(db);
        await settings.EnsureTableAsync();
        var es = new ETrackSettingsService(settings, new FakeBox());
        await es.SaveAsync(true, "kodbus", "93988", 5, 5000);   // العتبة ٥٠٠٠ كم

        var office = new Office { Code = "OL1", Name = "مكتب الزيت", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "OL-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id, IsActive = true };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();

        // الجهاز قطع ٦٠٠٠ كم — فوق العتبة، ولا صيانة زيت مسجّلة
        var device = new TrackingDevice { Label = "OL-1 جهاز", VehicleId = bus.Id, IsActive = true, MileageM = 6_000_000L };
        db.TrackingDevices.Add(device);
        await db.SaveChangesAsync();

        var alerts = new AlertService(db, fx.Clock, settings);
        var svc = new TrackingOilAlertService(db, fx.Clock, settings, alerts, es);

        var raised = await svc.CheckAsync();
        Assert.Equal(1, raised);

        // لا تذكرة صيانة تلقائية — التنبيه فقط
        Assert.Empty(db.MaintenanceTickets.Where(m => m.BusId == bus.Id).ToList());

        // التشغيل الثاني بلا مسافة جديدة → لا تكرار
        Assert.Equal(0, await svc.CheckAsync());

        // مسافة جديدة ١٢٠٠ كم → تنبيه مرة أخرى
        device.MileageM = 7_200_000L;
        await db.SaveChangesAsync();
        Assert.Equal(1, await svc.CheckAsync());

        // حافلة أخرى تحت العتبة لا تُنبَّه
        var bus2 = new Bus { Number = "OL-2", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id, IsActive = true };
        db.Buses.Add(bus2);
        await db.SaveChangesAsync();
        db.TrackingDevices.Add(new TrackingDevice { Label = "OL-2 جهاز", VehicleId = bus2.Id, IsActive = true, MileageM = 1_000_000L });
        await db.SaveChangesAsync();
        Assert.Equal(0, await svc.CheckAsync());
    }
}
