using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// توزيع المقاعد بين المكاتب والمكاتب المشتركة والمشرف:
/// النطاقات تُحفظ ولا تتداخل، ومكتب بلا نطاق لا يبيع، ومكتب مشترك يرى الرحلة ويبيع على مقاعدها.
/// </summary>
public class TripAllocationTests
{
    [Fact(DisplayName = "توزيع المقاعد: حفظ النطاقات، رفض التداخل، بيع داخل النطاق فقط، والمكتب المشترك يرى الرحلة")]
    public async Task Allocation_And_Shared()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var o1 = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o3 = new Office { Code = "OF3", Name = "مكتب جهينة", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2, o3);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk2 = new AppUser { UserName = "c2", FullName = "موظف طهطا", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = o2.Id, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk3 = new AppUser { UserName = "c3", FullName = "موظف جهينة", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = o3.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(owner, clerk2, clerk3);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var a2 = new Actor(clerk2.Id, "c2", Role.BookingClerk, "اختبار", o2.Id);
        var a3 = new Actor(clerk3.Id, "c3", Role.BookingClerk, "اختبار", o3.Id);

        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var supervisors = new SupervisorService(db, fx.Clock, audit);
        var sup = (await supervisors.AddAsync(actor, "سيد المشرف", "01111110009", o1.Id, 100m)).Value!;
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = o1.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = o1.Id })).Value!;

        // تداخل النطاقات يُرفض.
        var overlap = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-22", Time = "14:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = o1.Id,
            AllocOffice = new[] { o1.Id.ToString(), o2.Id.ToString() },
            AllocFrom = new[] { "1", "20" },
            AllocTo = new[] { "25", "30" }
        });
        Assert.False(overlap.Succeeded);
        Assert.Equal("alloc_overlap", overlap.Code);

        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-22", Time = "14:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = o1.Id,
            SupervisorId = sup.Id, DriverPay = 300m, SupervisorPay = 100m,
            AllocOffice = new[] { o1.Id.ToString(), o2.Id.ToString() },
            AllocFrom = new[] { "1", "26" },
            AllocTo = new[] { "25", "50" },
            SharedOffice = new[] { o3.Id.ToString() }
        })).Value!;
        Assert.Equal("سيد المشرف", trip.SupervisorName);
        Assert.Equal(300m, trip.DriverPay);
        Assert.Equal((1, 25), TripService.AllocOf(trip.SeatAllocJson, o1.Id));
        Assert.Equal((26, 50), TripService.AllocOf(trip.SeatAllocJson, o2.Id));
        Assert.Contains(o3.Id, TripService.SharedOf(trip.SharedOfficesJson));

        var booking = new BookingService(db, fx.Clock, audit);
        // مكتب طهطا يبيع داخل نطاقه (26–50).
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 30, PassengerName = "كريم حمدي", PassengerPhone = "01022422986" }, a2)).Succeeded);
        // وخارج نطاقه يُرفض.
        var outOfRange = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 5, PassengerName = "حسين", PassengerPhone = "01288526639" }, a2);
        Assert.False(outOfRange.Succeeded);
        Assert.Equal("seat_not_in_range", outOfRange.Code);

        // المكتب المشترك يرى الرحلة (مع أن الرحلة لمكتب آخر).
        var seen = await trips.SearchAsync(new TripQuery { Take = 50 }, a3);
        Assert.Contains(seen, t => t.Id == trip.Id);

        // مكتب ليس مشتركًا وليس له نطاق لا يراها ولا يبيع عليها.
        var o4 = new Office { Code = "OF4", Name = "مكتب صدفا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(o4);
        await db.SaveChangesAsync();
        var clerk4 = new AppUser { UserName = "c4", FullName = "موظف صدفا", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = o4.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(clerk4);
        await db.SaveChangesAsync();
        var a4 = new Actor(clerk4.Id, "c4", Role.BookingClerk, "اختبار", o4.Id);
        Assert.DoesNotContain(await trips.SearchAsync(new TripQuery { Take = 50 }, a4), t => t.Id == trip.Id);
        var denied = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 3, PassengerName = "حجاج", PassengerPhone = "01025032878" }, a4);
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);
    }
}
