using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك 23 ديسمبر: نافذة «تثبيت مقعد هاتفي» تقبل أكثر من مقعد في الطلب الواحد،
/// باسم وهاتف واحدين، ومدة تعليق واحدة تنتهي عنها كلها معًا، وكل مقعد يظهر في صفه.
/// </summary>
public class MultiHoldTests
{
    private static HoldService Holds(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
        => new(db, new AuditService(db, fx.Clock), fx.Clock);

    [Fact(DisplayName = "تثبيت ثلاثة مقاعد في طلب واحد: نفس الاسم والهاتف ونفس لحظة الانتهاء")]
    public async Task ThreeSeats_ShareNamePhoneAndExpiry()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 10, price: 100m);
        var actor = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);
        var holds = Holds(db, fx);

        var expiry = fx.Clock.UtcNow.AddMinutes(20);
        foreach (var seat in new[] { 2, 5, 9 })
        {
            var r = await holds.CreateAsync(ids.TripId, seat, "متصل واحد", "01000000011", 20, actor, default, expiry);
            Assert.True(r.Succeeded, r.Error);
        }

        var active = await holds.ActiveAsync(ids.TripId);
        Assert.Equal(3, active.Count);
        Assert.Equal(new[] { 2, 5, 9 }, active.Select(h => h.SeatNumber).OrderBy(n => n).ToArray());
        Assert.All(active, h => Assert.Equal("متصل واحد", h.PassengerName));
        Assert.All(active, h => Assert.Equal("01000000011", h.PassengerPhone));
        Assert.All(active, h => Assert.Equal(expiry, h.ExpiresAtUtc));
    }

    [Fact(DisplayName = "لا يُثبَّت مقعد عليه تذكرة سارية أو تثبيت آخر، ويُثبَّت الباقي")]
    public async Task TakenSeat_IsRejected_OthersHeld()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 10, price: 100m);
        var actor = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var holds = Holds(db, fx);

        var sold = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 4, PassengerName = "راكب", PaidCash = 100m }, actor);
        Assert.True(sold.Succeeded, sold.Error);

        var ok1 = await holds.CreateAsync(ids.TripId, 3, "متصل", "01000000022", 15, actor);
        var bad = await holds.CreateAsync(ids.TripId, 4, "متصل", "01000000022", 15, actor);
        var ok2 = await holds.CreateAsync(ids.TripId, 6, "متصل", "01000000022", 15, actor);

        Assert.True(ok1.Succeeded, ok1.Error);
        Assert.False(bad.Succeeded);
        Assert.True(ok2.Succeeded, ok2.Error);
        Assert.Equal(2, (await holds.ActiveAsync(ids.TripId)).Count);
    }

    [Fact(DisplayName = "كل مقعد مثبَّت يظهر في صف مستقل في كشف قائمة الركاب")]
    public async Task Manifest_ListsEveryHeldSeat()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 10, price: 100m);
        var actor = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);
        var holds = Holds(db, fx);
        foreach (var seat in new[] { 1, 4, 7 }) await holds.CreateAsync(ids.TripId, seat, "متصل", "01000000033", 15, actor);

        var view = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Trips", "Manifest.cshtml")));
        Assert.Contains("foreach (var h in Model.Holds)", view);
        Assert.Contains("@h.SeatNumber", view);

        var active = await holds.ActiveAsync(ids.TripId);
        Assert.Equal(3, active.Count);
        Assert.Equal(3, active.Select(h => h.SeatNumber).Distinct().Count());
    }
}
