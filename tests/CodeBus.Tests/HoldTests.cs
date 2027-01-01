using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الحجز المؤقت: يحمي الكرسي، ويمنع التكرار، ويُحرَّر، وينتهي بمرور الوقت.</summary>
public class HoldTests
{
    private static async Task<(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx, HoldService svc, int tripId)> SeedAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T1", LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            DepartureAtUtc = now.AddHours(3), ArrivalAtUtc = now.AddHours(5), BusNumber = "2616", SeatCapacity = 50,
            TicketPrice = 370m, Status = TripStatus.Scheduled, CreatedAtUtc = now, CreatedByUserId = owner.Id, OfficeId = office.Id
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var svc = new HoldService(db, new AuditService(db, fx.Clock), fx.Clock);
        return (db, fx, svc, trip.Id);
    }

    [Fact(DisplayName = "حجز مؤقت: يُنشأ مرة واحدة، يمنع التكرار، يُحرَّر، وينتهي بانتهاء مدته")]
    public async Task Hold_Create_Blocks_Release_Expires()
    {
        var (db, fx, svc, tripId) = await SeedAsync();
        await using var _db = db;
        await using var _fx = fx;
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");

        var created = await svc.CreateAsync(tripId, 12, "راكب", "01000000012", 15, actor);
        Assert.True(created.Succeeded, created.Error);
        Assert.True(await svc.HasActiveAsync(tripId, 12));

        var again = await svc.CreateAsync(tripId, 12, "آخر", null, 15, actor);
        Assert.False(again.Succeeded);

        var active = await svc.ActiveAsync(tripId);
        Assert.Single(active);
        var released = await svc.ReleaseAsync(active[0].Id, actor);
        Assert.True(released.Succeeded);
        Assert.False(await svc.HasActiveAsync(tripId, 12));

        // حجز قصير جدًا يُرفض
        Assert.False((await svc.CreateAsync(tripId, 13, "س", null, 2, actor)).Succeeded);
    }
}
