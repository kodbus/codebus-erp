using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الرحلات الخارجية: تُسجَّل بعلامة خارجية وتُفلتر وحدها دون غيرها.</summary>
public class ExternalTripTests
{
    [Fact(DisplayName = "رحلة خارجية: تُنشأ بالعلامة، وتصفية «خارجية» تُرجعها وحدها")]
    public async Task ExternalTrip_IsFlaggedAndFiltered()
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

        var normal = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا - سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
            Date = "2026-12-25", Time = "08:00", TicketPrice = 50m,
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id, DurationMinutes = 120
        });
        Assert.True(normal.Succeeded, normal.Error);

        var external = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا - القاهرة", OriginCity = "طهطا", DestinationCity = "القاهرة",
            Date = "2026-12-26", Time = "20:00", TicketPrice = 250m, IsExternal = true,
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id, DurationMinutes = 600
        });
        Assert.True(external.Succeeded, external.Error);
        Assert.True(external.Value!.IsExternal);

        var onlyExternal = await trips.SearchAsync(new TripQuery { External = true }, actor);
        Assert.Single(onlyExternal);
        Assert.Equal("طهطا - القاهرة", onlyExternal[0].LineName);
        Assert.Equal(2, (await trips.SearchAsync(new TripQuery(), actor)).Count);
    }
}
