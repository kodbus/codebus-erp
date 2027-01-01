using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل فكرة المالك ٣ (٢٨ ديسمبر): المسافة الفعلية للرحلة تُقيَّد تلقائيًا من مسافة جهاز التتبّع (GPS)
/// — تُختم قراءة الانطلاق عند أول انتقال إلى «انطلقت»، وتُحسب الفعلية عند الإغلاق، وتُقارن بالمخطط عند وجوده.
/// لا تُقدَّر بلا جهاز: تبقى فارغة.
/// </summary>
public class TripGpsDistanceTests
{
    /// <summary>يسجّل فحص ما قبل الرحلة كاملًا (كل البنود سليمة) — شرط الانطلاق بعد الدفعة ب.</summary>
    private static async Task CompleteCheckAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx, Actor actor, int tripId, int busId, int officeId)
    {
        var svc = new PreTripCheckService(db, fx.Clock, new AuditService(db, fx.Clock));
        // أمر المالك ٢٨ ديسمبر: لا اكتمال بلا صورة لكل بند مصوَّر ولا بلا توقيع.
        var items = PreTripCheckService.All.Select(c => new PreTripCheckService.ItemInput(c.Key, "ok", null)).ToList();
        var photos = PreTripCheckService.PhotoCatalog.ToDictionary(c => c.Key, c => "pretrip/p.jpg");
        var r = await svc.SaveAsync(actor, tripId, busId, "سائق الاختبار", null, items, photos, "pretrip/s.png");
        Assert.True(r.Ok, r.Message);
    }

    [Fact(DisplayName = "٣: قراءة الانطلاق تُختم، والفعلية تُحسب عند الإغلاق، وبلا جهاز تبقى فارغة")]
    public async Task Gps_Distance_Stamped_And_Computed()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 2, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "GP1", Name = "مكتب التتبّع", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerGP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerGP", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "GP-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "GP-2", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = new Driver { FullName = "سائق التتبّع", OfficeId = office.Id, IsActive = true };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        // جهاز على الحافلة الأولى: 1000 كم ثم 1042.5 كم
        var dev = new TrackingDevice { Label = "GP-1 جهاز", Imei = "GP1", IsActive = true, VehicleId = bus.Id, MileageM = 1_000_000 };
        db.TrackingDevices.Add(dev);
        await db.SaveChangesAsync();

        var trips = new TripService(db, fx.Clock, audit);
        CreateTripRequest Req(int busId, string time = "08:00") => new()
        {
            LineName = "القاهرة — أسيوط", OriginCity = "القاهرة", DestinationCity = "أسيوط",
            TicketPrice = 200m, DurationMinutes = 300, Date = "2026-12-29", Time = time,
            OfficeId = office.Id, BusId = busId, DriverId = driver.Id
        };

        var t1 = (await trips.CreateAsync(actor, Req(bus.Id))).Value!;
        await CompleteCheckAsync(db, fx, actor, t1.Id, bus.Id, office.Id);   // لا انطلاق بلا فحص موقّع (الدفعة ب)
        Assert.True((await trips.ChangeStatusAsync(actor, t1.Id, TripStatus.Departed)).Succeeded);
        var afterDepart = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == t1.Id);
        Assert.Equal(1000m, afterDepart.GpsStartKm);
        Assert.Null(afterDepart.GpsActualKm);

        dev.MileageM = 1_042_500;
        await db.SaveChangesAsync();
        Assert.True((await trips.CloseTripAsync(actor, t1.Id)).Succeeded);
        var afterClose = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == t1.Id);
        Assert.Equal(42.5m, afterClose.GpsActualKm);

        // رحلة بحافلة بلا جهاز: تبقى المسافة فارغة (لا تخمين)
        var t2 = (await trips.CreateAsync(actor, Req(bus2.Id, "14:00"))).Value!;
        await CompleteCheckAsync(db, fx, actor, t2.Id, bus2.Id, office.Id);
        Assert.True((await trips.ChangeStatusAsync(actor, t2.Id, TripStatus.Departed)).Succeeded);
        Assert.True((await trips.CloseTripAsync(actor, t2.Id)).Succeeded);
        var noDevice = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == t2.Id);
        Assert.Null(noDevice.GpsStartKm);
        Assert.Null(noDevice.GpsActualKm);
    }
}
