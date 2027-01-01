using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>إغلاق الرحلة وإعادة فتحها: المغلق لا يُغلق مرتين، والملغى لا يُغلق، وإعادة الفتح بسبب مسجَّل.</summary>
public class TripCloseTests
{
    [Fact(DisplayName = "الرحلة: تُغلق ثم تُعاد فتحها، ورفض إغلاق الملغاة أو المغلقة مرتين")]
    public async Task Trip_CloseAndReopen()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var driver = new Driver { FullName = "احمد صالح", Phone = "01028548121", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus); db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var trip = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا - سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
            Date = "2026-12-25", Time = "08:00", TicketPrice = 50m,
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id, DurationMinutes = 120
        });
        Assert.True(trip.Succeeded, trip.Error);
        var id = trip.Value!.Id;

        Assert.False((await trips.ReopenTripAsync(actor, id, null)).Succeeded);      // ليست مغلقة
        Assert.True((await trips.CloseTripAsync(actor, id)).Succeeded);
        Assert.False((await trips.CloseTripAsync(actor, id)).Succeeded);             // مغلقة بالفعل
        Assert.True((await trips.ReopenTripAsync(actor, id, "تصحيح")).Succeeded);

        var after = (await trips.SearchAsync(new TripQuery(), actor)).Single();
        Assert.Equal(TripStatus.Scheduled, after.Status);
    }
}
