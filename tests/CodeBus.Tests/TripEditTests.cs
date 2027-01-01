using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تعديل الرحلة من داخل شاشتها: يحفظ الحقول، ويمنع حافلة أصغر من المحجوز، ويرفض المكتملة.</summary>
public class TripEditTests
{
    [Fact(DisplayName = "تعديل الرحلة: يحفظ التعديل، ويمنع سعة أقل من المحجوز، ويرفض تعديل المكتملة")]
    public async Task EditTrip_Guards()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 21, 7, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 10, price: 100m);
        var owner = await db.Users.FirstAsync(u => u.Id == ids.OwnerId);
        var actor = ids.As(owner.Id, owner.UserName, Role.Owner);
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));

        var ok = await trips.UpdateAsync(actor, ids.TripId, new CreateTripRequest
        {
            LineName = "القاهرة - الإسكندرية", OriginCity = "القاهرة", DestinationCity = "الإسكندرية",
            Date = "2026-12-27", Time = "09:30", BusId = ids.BusId, DriverId = ids.DriverId,
            SeatCapacity = 10, TicketPrice = 150m, DurationMinutes = 200
        });
        Assert.True(ok.Succeeded, ok.Error);
        var stored = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == ids.TripId);
        Assert.Equal(150m, stored.TicketPrice);
        Assert.Equal(new DateTime(2026, 12, 27, 7, 30, 0, DateTimeKind.Utc), stored.DepartureAtUtc);

        // حجز كراسي ثم محاولة حافلة أصغر من المحجوز: مرفوضة.
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        for (var seat = 1; seat <= 8; seat++)
        {
            Assert.True((await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = ids.TripId, SeatNumber = seat, PassengerName = "راكب " + seat, PassengerPhone = "0100000000" + seat
            }, clerk)).Succeeded);
        }
        var small = new Bus { Number = "900", SeatCapacity = 5, BusType = "ميني باص", OfficeId = ids.OfficeId, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(small);
        await db.SaveChangesAsync();
        var refused = await trips.UpdateAsync(actor, ids.TripId, new CreateTripRequest
        {
            LineName = "القاهرة - الإسكندرية", OriginCity = "القاهرة", DestinationCity = "الإسكندرية",
            Date = "2026-12-27", Time = "09:30", BusId = small.Id, DriverId = ids.DriverId,
            SeatCapacity = 5, TicketPrice = 150m, DurationMinutes = 200
        });
        Assert.False(refused.Succeeded);
        Assert.Equal("capacity_below_sold", refused.Code);

        // رحلة مكتملة لا تُعدَّل.
        Assert.True((await trips.ChangeStatusAsync(actor, ids.TripId, TripStatus.Completed)).Succeeded);
        var completed = await trips.UpdateAsync(actor, ids.TripId, new CreateTripRequest
        {
            LineName = "خط آخر", Date = "2026-12-28", Time = "10:00", BusId = ids.BusId,
            DriverId = ids.DriverId, TicketPrice = 100m
        });
        Assert.False(completed.Succeeded);
        Assert.Equal("trip_completed", completed.Code);
    }
}
