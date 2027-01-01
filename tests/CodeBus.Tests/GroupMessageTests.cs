using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>رسالة جماعية / كشف ركاب: التذاكر السارية فقط مرتبة بالمقعد، والملغاة لا تظهر، ورحلة مكتب آخر محجوبة.</summary>
public class GroupMessageTests
{
    [Fact(DisplayName = "رسالة جماعية: ركاب الرحلة السارية فقط بالمقعد، والملغاة لا تُدرج، ورحلة مكتب آخر محجوبة")]
    public async Task PassengerList_OnlyIssuedSortedBySeat()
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

        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = o1.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "2616", SeatCapacity = 50, BusType = "عادية", OfficeId = o2.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = o1.Id })).Value!;
        var driver2 = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سيد محمد", Phone = "01111110002", OfficeId = o2.Id })).Value!;

        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            OriginCity = "جهينة", DestinationCity = "المرج", LineName = "جهينة ← المرج",
            Date = "2026-12-21", Time = "14:00",
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 370m, OfficeId = o1.Id
        })).Value!;
        var trip2Result = await trips.CreateAsync(actor, new CreateTripRequest
        {
            OriginCity = "طهطا", DestinationCity = "القاهرة", LineName = "طهطا ← القاهرة",
            Date = "2026-12-21", Time = "15:00",
            BusNumber = bus2.Number, BusId = bus2.Id, DriverId = driver2.Id, TicketPrice = 370m, OfficeId = o2.Id
        });
        Assert.True(trip2Result.Succeeded, trip2Result.Error);
        var trip2 = trip2Result.Value!;

        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var t5 = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 5, PassengerName = "كريم حمدي", PassengerPhone = "01022422986" }, actor);
        var t2 = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 2, PassengerName = "حسين", PassengerPhone = "01288526639" }, actor);
        var t9 = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 9, PassengerName = "حجاج", PassengerPhone = "01025032878" }, actor);
        Assert.True(t5.Succeeded && t2.Succeeded && t9.Succeeded, t5.Error + t2.Error + t9.Error);

        // إلغاء تذكرة المقعد ٩: لا تظهر في الكشف.
        var cancel = await booking.CancelTicketAsync(t9.Value!.Id, "طلب العميل", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        var list = await trips.PassengerListAsync(actor, trip.Id);
        Assert.True(list.Succeeded, list.Error);
        Assert.Equal(2, list.Value!.Count);
        Assert.Equal(new[] { 2, 5 }, list.Value.Select(t => t.SeatNumber).ToArray());

        // رحلة مكتب آخر: موظف المكتب الأول لا يراها.
        var clerk = new Actor(77, "clerk", Role.BookingClerk, "اختبار", o1.Id);
        var denied = await trips.PassengerListAsync(clerk, trip2.Id);
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);
    }
}
