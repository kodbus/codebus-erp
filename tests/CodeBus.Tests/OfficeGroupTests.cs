using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>مجموعتا الصعيد والقاهرة: تُحفظ على المكتب وتُصفّي قائمة الرحلات.</summary>
public class OfficeGroupTests
{
    [Fact(DisplayName = "تصفية الرحلات بالمجموعة تُرجع رحلات مكاتب تلك المجموعة فقط")]
    public async Task Trips_FilterByGroup()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var said = new Office { Code = "OF-S", Name = "مكتب سوهاج", Group = "said", IsActive = true, CreatedAtUtc = now };
        var cairo = new Office { Code = "OF-C", Name = "مكتب القاهرة", Group = "cairo", IsActive = true, CreatedAtUtc = now };
        db.Offices.AddRange(said, cairo);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        foreach (var (office, code) in new[] { (said, "S1"), (cairo, "C1") })
        {
            db.Trips.Add(new Trip
            {
                Code = code, LineName = "خط", OriginCity = "أ", DestinationCity = "ب", DepartureAtUtc = now.AddHours(4),
                ArrivalAtUtc = now.AddHours(6), BusNumber = "1", SeatCapacity = 50, TicketPrice = 100m,
                Status = TripStatus.Scheduled, CreatedAtUtc = now, CreatedByUserId = owner.Id, OfficeId = office.Id
            });
        }
        await db.SaveChangesAsync();

        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var saidTrips = await trips.SearchAsync(new TripQuery { Group = "said" }, actor);
        Assert.Single(saidTrips);
        Assert.Equal("S1", saidTrips[0].Code);

        var cairoTrips = await trips.SearchAsync(new TripQuery { Group = "cairo" }, actor);
        Assert.Single(cairoTrips);
        Assert.Equal("C1", cairoTrips[0].Code);

        var all = await trips.SearchAsync(new TripQuery(), actor);
        Assert.Equal(2, all.Count);
    }
}
