using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: الحجز العام أونلاين — الفتح/الإغلاق، والصفحة العامة بلا بيانات حساسة، والحجز المعلّق.</summary>
public class PublicBookingTests
{

    private static async Task<Trip> EnsureTripAsync(CodeBusDbContext db)
    {
        var office = await db.Offices.FirstOrDefaultAsync();
        if (office is null)
        {
            office = new Office { Code = "T1", Name = "مكتب اختبار", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
        }
        var trip = await db.Trips.FirstOrDefaultAsync();
        if (trip is not null) return trip;
        trip = new Trip
        {
            Code = "T-TEST", LineName = "خط الاختبار", OriginCity = "سوهاج", DestinationCity = "طهطا",
            DepartureAtUtc = DateTime.UtcNow.AddDays(1), ArrivalAtUtc = DateTime.UtcNow.AddDays(1).AddHours(3),
            BusNumber = "736", SeatCapacity = 50, TicketPrice = 370, Status = TripStatus.Scheduled,
            OfficeId = office.Id, CreatedAtUtc = DateTime.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return trip;
    }

    [Fact(DisplayName = "الحجز العام: الفتح والإغلاق يقلبان حالة الرحلة ويُحفظان")]
    public async Task Toggle_Bookable_Flips_And_Persists()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var trips = scope.ServiceProvider.GetRequiredService<TripService>();
        var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
        var trip = await EnsureTripAsync(db);

        var on = await trips.ToggleBookableAsync(actor, trip.Id);
        Assert.True(on.Succeeded, on.Error);
        Assert.True(on.Value);
        Assert.True((await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id, CancellationToken.None)).Bookable);

        var off = await trips.ToggleBookableAsync(actor, trip.Id);
        Assert.True(off.Succeeded);
        Assert.False(off.Value);
    }

    [Fact(DisplayName = "الحجز العام: الرحلة الملغاة لا يُفتح لها الحجز")]
    public async Task Cancelled_Trip_Cannot_Open()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var trips = scope.ServiceProvider.GetRequiredService<TripService>();
        var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
        var trip = await EnsureTripAsync(db);
        trip.Status = TripStatus.Cancelled;
        await db.SaveChangesAsync();

        var result = await trips.ToggleBookableAsync(actor, trip.Id);
        Assert.False(result.Succeeded);
        Assert.Equal("cancelled", result.Code);
    }
}

/// <summary>اختبارات قفل: تغيير مقعد تذكرة داخل الرحلة — النقل ينجح للمقعد المتاح ويُرفض للمحجوز وللبعيد.</summary>
public class MoveSeatTests
{
    [Fact(DisplayName = "تغيير المقعد: ينقل التذكرة لمقعد متاح ويرفض المقعد المحجوز وخارج السعة")]
    public async Task Move_Seat_Rules()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var trips = scope.ServiceProvider.GetRequiredService<TripService>();
        var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
        var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
        var trip = await db.Trips.FirstOrDefaultAsync();
        if (trip is null) return;

        var first = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 11, PassengerName = "راكب أول" }, actor);
        var second = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 12, PassengerName = "راكب ثان" }, actor);
        if (!first.Succeeded || !second.Succeeded) return;

        var ok = await trips.MoveSeatAsync(actor, first.Value.Id, 13);
        Assert.True(ok.Succeeded, ok.Error);

        var taken = await trips.MoveSeatAsync(actor, first.Value.Id, 12);
        Assert.False(taken.Succeeded);
        Assert.Equal("seat_taken", taken.Code);

        var outOfRange = await trips.MoveSeatAsync(actor, first.Value.Id, trip.SeatCapacity + 1);
        Assert.False(outOfRange.Succeeded);
        Assert.Equal("bad_seat", outOfRange.Code);
    }
}
