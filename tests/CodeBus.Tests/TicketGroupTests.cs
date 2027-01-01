using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شاشتا «الكراسي والتذاكر - الصعيد» و«- القاهرة»: كل شاشة تُظهر تذاكر مجموعتها فقط.
/// </summary>
public class TicketGroupTests
{
    [Fact(DisplayName = "تصفية التذاكر بالمجموعة: تذكرة الصعيد لا تظهر في شاشة القاهرة وبالعكس")]
    public async Task Tickets_Filter_By_Office_Group()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var said = new Office { Code = "S1", Name = "مكتب سوهاج", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var cairo = new Office { Code = "C1", Name = "مكتب القاهرة", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(said, cairo);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var booking = new BookingService(db, fx.Clock, audit);

        async Task<int> MakeTrip(Office office, string line)
        {
            var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B" + office.Code, SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
            var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق " + office.Name, Phone = "0100000000" + office.Id, OfficeId = office.Id })).Value!;
            var t = (await trips.CreateAsync(actor, new CreateTripRequest
            {
                LineName = line, OriginCity = "سوهاج", DestinationCity = "القاهرة",
                Date = "2026-12-23", Time = "08:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
                TicketPrice = 300m, OfficeId = office.Id
            })).Value!;
            return t.Id;
        }

        var saidTrip = await MakeTrip(said, "سوهاج ← القاهرة");
        var cairoTrip = await MakeTrip(cairo, "القاهرة ← سوهاج");
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = saidTrip, SeatNumber = 1, PassengerName = "راكب الصعيد", PassengerPhone = "01011112222" }, actor)).Succeeded);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = cairoTrip, SeatNumber = 1, PassengerName = "راكب القاهرة", PassengerPhone = "01033334444" }, actor)).Succeeded);

        var saidOnly = await booking.FindTicketsAsync(null, null, 100, default, "said");
        Assert.Single(saidOnly);
        Assert.Equal("راكب الصعيد", saidOnly[0].Ticket.PassengerName);

        var cairoOnly = await booking.FindTicketsAsync(null, null, 100, default, "cairo");
        Assert.Single(cairoOnly);
        Assert.Equal("راكب القاهرة", cairoOnly[0].Ticket.PassengerName);

        var all = await booking.FindTicketsAsync(null, null, 100);
        Assert.Equal(2, all.Count);
    }
}
