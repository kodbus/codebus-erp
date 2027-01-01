using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تتبّع الحافلة: الموقع يُحفظ ويُحدَّث لرحلة واحدة، ويُعلَن قديمًا بعد خمس دقائق، والإيقاف يوقف الحالة، ورحلة مكتب آخر محجوبة.</summary>
public class TrackingTests
{
    [Fact(DisplayName = "تتبّع الحافلة: تحديث الموقع، القديم بعد ٥ دقائق، الإيقاف، ورفض إحداثيات خطأ ورحلة مكتب آخر")]
    public async Task Share_Stale_Stop()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var o1 = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = o1.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "2616", SeatCapacity = 50, BusType = "عادية", OfficeId = o2.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = o1.Id })).Value!;
        var driver2 = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سيد محمد", Phone = "01111110002", OfficeId = o2.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-21", Time = "14:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = o1.Id
        })).Value!;
        var trip2 = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← القاهرة", OriginCity = "طهطا", DestinationCity = "القاهرة",
            Date = "2026-12-21", Time = "15:00", BusNumber = bus2.Number, BusId = bus2.Id, DriverId = driver2.Id,
            TicketPrice = 370m, OfficeId = o2.Id
        })).Value!;

        var tracking = new TrackingService(db, fx.Clock);

        Assert.Equal("invalid_coordinates", (await tracking.ShareAsync(actor, new ShareLocationRequest { TripId = trip.Id, Latitude = 200, Longitude = 30 })).Code);

        var shared = await tracking.ShareAsync(actor, new ShareLocationRequest { TripId = trip.Id, Latitude = 26.5, Longitude = 31.7, AccuracyMeters = 12 });
        Assert.True(shared.Succeeded, shared.Error);
        Assert.Equal("live", tracking.StateOf(shared.Value));

        // تحديث ثانٍ لا ينشئ صفًا جديدًا.
        Assert.True((await tracking.ShareAsync(actor, new ShareLocationRequest { TripId = trip.Id, Latitude = 26.6, Longitude = 31.8 })).Succeeded);
        var stored = await tracking.GetAsync(actor, trip.Id);
        Assert.NotNull(stored);
        Assert.Equal(26.6, stored!.Latitude, 3);

        // بعد ٦ دقائق: قديم.
        ((FixedClock)fx.Clock).UtcNow = fx.Clock.UtcNow.AddMinutes(6);
        Assert.Equal("stale", tracking.StateOf(await tracking.GetAsync(actor, trip.Id)));

        // الإيقاف.
        Assert.True((await tracking.StopAsync(actor, trip.Id)).Succeeded);
        Assert.Equal("stopped", tracking.StateOf(await tracking.GetAsync(actor, trip.Id)));

        // موظف مكتب أول لا يرى موقع رحلة مكتب آخر.
        Assert.True((await tracking.ShareAsync(actor, new ShareLocationRequest { TripId = trip2.Id, Latitude = 26.4, Longitude = 31.6 })).Succeeded);
        var clerk = new Actor(88, "clerk", Role.BookingClerk, "اختبار", o1.Id);
        Assert.Null(await tracking.GetAsync(clerk, trip2.Id));
        Assert.Equal("forbidden", (await tracking.ShareAsync(clerk, new ShareLocationRequest { TripId = trip2.Id, Latitude = 26.4, Longitude = 31.6 })).Code);
    }
}
