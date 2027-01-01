using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// وقت التحرك من المحطة على التذكرة (القديمة: btime): يُدخل في البيع المفرد والبيع المتعدد وتعديل التذكرة،
/// ويتقدّم على وقت الرحلة في العرض، وساعة الحضور = وقت التحرك − ٣٠ دقيقة.
/// </summary>
public class TicketTimeLockTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "TT", Name = "مكتب الوقت", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner3", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner3", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-TT", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000002", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-23", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip);
    }

    [Fact(DisplayName = "وقت التذكرة يُحفظ على التذكرة ويتقدّم على وقت الرحلة")]
    public async Task Boarding_Time_Is_Saved_On_Ticket()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب وقت", PassengerPhone = "01000000041",
            PaidCash = 370m, BoardingTime = "21:15"
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("21:15", r.Value!.BoardingTime);
        Assert.Equal("09:15 م", Fmt.Time12Of(r.Value.BoardingTime, trip.DepartureAtUtc));
    }

    [Fact(DisplayName = "ساعة الحضور = وقت التحرك − ٣٠ دقيقة، وبلا وقت تذكرة تُحسب من وقت الرحلة")]
    public async Task Boarding_Clock_Is_Half_Hour_Earlier()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        Assert.Equal("الحضور 08:45 م · التحرك 09:15 م", Fmt.BoardingClock("21:15", trip.DepartureAtUtc));
        // رحلة 8:00 م ← الحضور 7:30 م
        Assert.Equal("الحضور 07:30 م · التحرك 08:00 م", Fmt.BoardingClock(null, trip.DepartureAtUtc));
        Assert.Equal("08:00 م", Fmt.Time12Of(null, trip.DepartureAtUtc));
    }

    [Fact(DisplayName = "وقت غير صالح أو فارغ يُخزَّن فارغًا (يعني وقت الرحلة)")]
    public void Normalize_Time_Rejects_Garbage()
    {
        Assert.Null(Fmt.NormalizeTime(null));
        Assert.Null(Fmt.NormalizeTime("  "));
        Assert.Null(Fmt.NormalizeTime("مساءً"));
        Assert.Equal("07:05", Fmt.NormalizeTime("7:05"));
        Assert.Equal("19:05", Fmt.NormalizeTime("19:05"));
    }

    [Fact(DisplayName = "تعديل التذكرة يغيّر وقت التحرك، وتركه فارغًا يرجعه لوقت الرحلة")]
    public async Task Edit_Changes_Boarding_Time()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب تعديل وقت", PassengerPhone = "01000000042",
            PaidCash = 370m, BoardingTime = "20:30"
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        var id = r.Value!.Id;

        var up = await booking.UpdateTicketAsync(id, "راكب تعديل وقت", "01000000042", null, null, null, null, null, null, null,
            actor, default, boardingTime: "22:10");
        Assert.True(up.Succeeded, up.Error);
        var t = await db.Tickets.AsNoTracking().FirstAsync(x => x.Id == id);
        Assert.Equal("22:10", t.BoardingTime);

        var clear = await booking.UpdateTicketAsync(id, "راكب تعديل وقت", "01000000042", null, null, null, null, null, null, null,
            actor, default, boardingTime: "");
        Assert.True(clear.Succeeded, clear.Error);
        Assert.Null((await db.Tickets.AsNoTracking().FirstAsync(x => x.Id == id)).BoardingTime);
    }

    [Fact(DisplayName = "الشاشات فيها حقل وقت التحرك: البيع المفرد والبيع المتعدد والتعديل وعرض التذكرة")]
    public void Screens_Carry_Boarding_Time()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        string R(params string[] p) => File.ReadAllText(Path.GetFullPath(Path.Combine(web, Path.Combine(p))));

        var details = R("Views", "Trips", "Details.cshtml");
        Assert.Contains("asp-for=\"Booking.BoardingTime\"", details);
        Assert.Contains("name=\"Booking.BoardingTime\"", details);   // نافذة البيع المتعدد
        Assert.Contains("id=\"tmBt\"", details);

        var edit = R("Views", "Tickets", "Edit.cshtml");
        Assert.Contains("BoardingTime", edit);   // حقل وقت التحرك لكل مقعد في صفحة تعديل الحجز

        var view = R("Views", "Tickets", "View.cshtml");
        Assert.Contains("Fmt.BoardingClock", view);
    }
}
