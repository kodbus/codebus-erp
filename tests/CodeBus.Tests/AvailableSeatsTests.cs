using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>شاشة «المقاعد المتاحة»: مجموع المتاح في الرحلات القادمة = السعة ناقص المحجوز، ويرفض مكتبًا آخر.</summary>
public class AvailableSeatsTests
{
    [Fact(DisplayName = "المقاعد المتاحة: مجموع المتاح من السعة ناقص المحجوز، وتُحجب رحلة مكتب آخر")]
    public async Task Seats_ScreenTotals()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 10, price: 100m);
        var owner = await db.Users.FirstAsync(u => u.Id == ids.OwnerId);
        var ownerActor = ids.As(owner.Id, owner.UserName, Role.Owner);

        var upcoming = await new TripService(db, fx.Clock, new AuditService(db, fx.Clock)).UpcomingAsync(20, ownerActor);
        Assert.Contains(upcoming, t => t.Id == ids.TripId);

        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var details = await trips.GetDetailsAsync(ids.TripId, ownerActor);
        Assert.NotNull(details);
        Assert.Equal(10, details!.AvailableSeats);

        // حجز كرسي واحد ينقص المتاح بمقدار واحد.
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        var booked = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 3, PassengerName = "راكب", PassengerPhone = "01000000000"
        }, clerk);
        Assert.True(booked.Succeeded, booked.Error);
        var after = await trips.GetDetailsAsync(ids.TripId, ownerActor);
        Assert.Equal(9, after!.AvailableSeats);

        // موظف مكتب آخر لا يرى تفاصيل رحلة ليست في مكتبه.
        var other = ids.As(ids.Clerk2Id, "clerk2", Role.BookingClerk, ids.Office2Id);
        Assert.Null(await trips.GetDetailsAsync(ids.TripId, other));
    }
}
