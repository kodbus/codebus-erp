using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تقييم الراكب (قرار المالك ٢٥ ديسمبر): رمز لكل تذكرة، تقييم واحد لكل رمز،
/// والتقرير يعطي متوسطات لكل رحلة وسائق ومكتب بلا أي اسم راكب.
/// </summary>
public class ReviewTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Clerk, Trip Trip,
        int TicketA, int TicketB, ReviewService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "RV", Name = "مكتب التقييم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "rvClerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "rvClerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "rvClerk", Role.Owner, "اختبار", office.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-RV1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق التقييم", Phone = "01000000701", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(mgr, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, audit);
        var a = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب أ", PassengerPhone = "01000000702", PaidCash = 400m }, actor);
        var b = await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب ب", PassengerPhone = "01000000703", PaidCash = 400m }, actor);
        Assert.True(a.Succeeded, a.Error);
        Assert.True(b.Succeeded, b.Error);
        return new Fx(fx, db, office, actor, trip, a.Value!.Id, b.Value!.Id, new ReviewService(db, fx.Clock));
    }

    [Fact(DisplayName = "رمز لكل تذكرة: يُنشأ مرة واحدة، والتقييم يُسجَّل مرة واحدة فقط")]
    public async Task Token_Is_Stable_And_One_Review_Per_Ticket()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var first = await f.Svc.EnsureForTicketAsync(f.TicketA);
        var again = await f.Svc.EnsureForTicketAsync(f.TicketA);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Token, again.Token);
        Assert.Equal(20, first.Token.Length);

        var ok = await f.Svc.SubmitAsync(first.Token, 4, 5, 3, "سائق ممتاز");
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(4, ok.Value!.TripRating);

        var twice = await f.Svc.SubmitAsync(first.Token, 1, 1, 1, null);
        Assert.False(twice.Succeeded);
        Assert.Equal("already_submitted", twice.Code);

        Assert.False((await f.Svc.SubmitAsync(first.Token, 9, 5, 5, null)).Succeeded);
    }

    [Fact(DisplayName = "التقرير: متوسط لكل رحلة وسائق ومكتب بلا أسماء ركاب، وأسوأ الملاحظات")]
    public async Task Summary_Averages_Without_Passenger_Names()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var r1 = await f.Svc.EnsureForTicketAsync(f.TicketA);
        var r2 = await f.Svc.EnsureForTicketAsync(f.TicketB);
        Assert.True((await f.Svc.SubmitAsync(r1.Token, 5, 4, 5, "رحلة مريحة")).Succeeded);
        Assert.True((await f.Svc.SubmitAsync(r2.Token, 2, 3, 1, "تأخير في الموعد")).Succeeded);

        var summary = await f.Svc.SummaryAsync();
        Assert.Equal(2, summary.Count);
        Assert.Equal(3.5m, summary.Average);
        Assert.Single(summary.Trips);
        Assert.Equal("طهطا ← رمسيس", summary.Trips[0].Name);
        Assert.Equal(3.5m, summary.Trips[0].Average);
        Assert.Single(summary.Drivers);
        Assert.Equal("سائق التقييم", summary.Drivers[0].Name);
        Assert.Equal(3.5m, summary.Drivers[0].Average);
        Assert.Single(summary.Offices);
        Assert.Equal(3m, summary.Offices[0].Average);
        Assert.Equal(2, summary.WorstNotes.Count);
        Assert.Equal("تأخير في الموعد", summary.WorstNotes[0].Note);

        // لا اسم راكب في أي مكان من التقرير.
        var all = string.Join(" | ", summary.Trips.Select(t => t.Name))
                  + " | " + string.Join(" | ", summary.WorstNotes.Select(w => w.Note));
        Assert.DoesNotContain("راكب أ", all);
        Assert.DoesNotContain("راكب ب", all);
    }
}
