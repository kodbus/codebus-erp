using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حجز أونلاين بمهلة (أمر المالك ٢٥ ديسمبر): الحجز المعلّق له رقم ومهلة معلنة للراكب،
/// وبعد انتهاء المهلة لا يُعرض ولا يُفتح، ويُتحرَّر الكرسي لغيره.
/// </summary>
public class PublicHoldDeadlineTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, HoldService Svc, Trip Trip, Actor Public)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PB", Name = "مكتب الحجز العام", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "pbOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "pbOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-PB1", SeatCapacity = 30, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000999", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-26", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, new HoldService(db, audit, fx.Clock), trip, new Actor(0, "زائر", Role.BookingClerk, "public", null));
    }

    [Fact(DisplayName = "الحجز المعلّق له مهلة محددة، ويُفتح برقمه قبل انتهائها")]
    public async Task Hold_Has_Deadline_And_Is_Findable()
    {
        var (fx, db, svc, trip, guest) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var created = await svc.CreateAsync(trip.Id, 7, "راكب الزائر", "01000000123", 15, guest);
        Assert.True(created.Succeeded, created.Error);

        var hold = await svc.LatestForSeatAsync(trip.Id, 7);
        Assert.NotNull(hold);
        Assert.Equal(15, (int)Math.Round((hold!.ExpiresAtUtc - fx.Clock.UtcNow).TotalMinutes));

        var found = await svc.FindAsync(hold.Id);
        Assert.NotNull(found);
        Assert.Equal(7, found!.SeatNumber);
        Assert.Equal(hold.ExpiresAtUtc, found.ExpiresAtUtc);
    }

    [Fact(DisplayName = "بعد انتهاء المهلة: لا يُعرض ولا يُفتح، والكرسي يُحجز لغيره")]
    public async Task Expired_Hold_Is_Not_Shown_And_Seat_Is_Free()
    {
        var (fx, db, svc, trip, guest) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        // أقصر مهلة مسموحة (٥ دقائق)، ثم نتقدّم بالوقت بعدها
        var created = await svc.CreateAsync(trip.Id, 9, "راكب أ", "01000000124", 5, guest);
        Assert.True(created.Succeeded, created.Error);
        var hold = await svc.LatestForSeatAsync(trip.Id, 9);
        Assert.NotNull(hold);

        ((FixedClock)fx.Clock).UtcNow = fx.Clock.UtcNow.AddMinutes(6);

        Assert.Empty(await svc.ActiveAsync(trip.Id));
        Assert.Null(await svc.FindAsync(hold!.Id));

        // الكرسي صار متاحًا لغيره
        var second = await svc.CreateAsync(trip.Id, 9, "راكب ب", "01000000125", 15, guest);
        Assert.True(second.Succeeded, second.Error);
        var again = await svc.LatestForSeatAsync(trip.Id, 9);
        Assert.NotNull(again);
        Assert.Equal("راكب ب", again!.PassengerName);
    }
}
