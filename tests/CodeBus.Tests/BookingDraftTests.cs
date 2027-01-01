using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ١٩ (أمر المالك ٢٧ ديسمبر): مسودة حجز لكل موظف وحده، بلا تذكرة وبلا أثر مالي، وتنتهي بعد ٢٤ ساعة.
/// </summary>
public class BookingDraftTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, BookingDraftService svc, Actor me, Actor other, int tripId)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "DRF", Name = "مكتب", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var u1 = new AppUser { UserName = "drf1", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var u2 = new AppUser { UserName = "drf2", FullName = "زميل", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(u1, u2); await db.SaveChangesAsync();
        var trip = new Trip { Code = "T-DRF", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", BusNumber = "1", OfficeId = office.Id, SeatCapacity = 40, DepartureAtUtc = fx.Clock.UtcNow.AddHours(3), ArrivalAtUtc = fx.Clock.UtcNow.AddHours(6), CreatedAtUtc = fx.Clock.UtcNow };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        return (fx, db, new BookingDraftService(db, fx.Clock),
            new Actor(u1.Id, "drf1", Role.BookingClerk, "اختبار", office.Id),
            new Actor(u2.Id, "drf2", Role.BookingClerk, "اختبار", office.Id), trip.Id);
    }

    [Fact(DisplayName = "المسودة لا تُصدر تذكرة ولا تمسّ الخزينة، وتظهر لصاحبها وحده")]
    public async Task Draft_Is_Private_And_Creates_No_Ticket()
    {
        var (fx, db, svc, me, other, tripId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var ticketsBefore = await db.Tickets.CountAsync();
        var treasuryBefore = await db.TreasuryTransactions.CountAsync();

        var r = await svc.SaveAsync(me, tripId, "راكب", "01000000000", "12", 150m, "اتفق معه");
        Assert.True(r.Succeeded, r.Error);

        Assert.Equal(ticketsBefore, await db.Tickets.CountAsync());          // لا تذكرة
        Assert.Equal(treasuryBefore, await db.TreasuryTransactions.CountAsync()); // لا حركة خزينة

        Assert.Single(await svc.MineAsync(me));
        Assert.Empty(await svc.MineAsync(other));                            // غيره لا يراها
        Assert.False((await svc.DeleteAsync(other, r.Value!.Id)).Succeeded);  // ولا يحذفها
    }

    [Fact(DisplayName = "مسودة واحدة لكل موظف ورحلة، وتنتهي بعد ٢٤ ساعة وتُحذف وحدها")]
    public async Task One_Draft_Per_Trip_And_Expires()
    {
        var (fx, db, svc, me, _o, tripId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        await svc.SaveAsync(me, tripId, "الأول", "0100", "5", null, null);
        await svc.SaveAsync(me, tripId, "الثاني", "0101", "6", 100m, null);
        var mine = await svc.MineAsync(me);
        Assert.Single(mine);
        Assert.Equal("الثاني", mine[0].PassengerName);
        Assert.Equal(24, (mine[0].ExpiresAtUtc - mine[0].SavedAtUtc).TotalHours, 1);

        // بعد ٢٥ ساعة: لا تظهر، وتُحذف عند أول حفظ/فتح
        var fx2Clock = new FixedClock(fx.Clock.UtcNow.AddHours(25));
        var svc2 = new BookingDraftService(db, fx2Clock);
        Assert.Empty(await svc2.MineAsync(me));
        Assert.Equal(1, await svc2.PurgeExpiredAsync());
        Assert.Equal(0, await db.BookingDrafts.CountAsync());
    }

    [Fact(DisplayName = "شاشة البيع تحفظ المسودة على الخادم وتستعيدها من الحساب")]
    public void Sale_Screen_Saves_And_Restores_Server_Draft()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Trips", "Details.cshtml"));
        var view = File.ReadAllText(path);
        Assert.Contains("/Drafts/SaveJson", view);
        Assert.Contains("/Drafts/Mine?tripId=", view);
        Assert.Contains("استعادة من حسابي", view);
    }
}
