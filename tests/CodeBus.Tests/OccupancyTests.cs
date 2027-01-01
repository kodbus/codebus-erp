using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>إشغال الرحلات: المقاعد والمباع والفارغ والإيراد ونسبة الإشغال لكل رحلة.</summary>
public class OccupancyTests
{
    [Fact(DisplayName = "إشغال الرحلات: يعدّ التذاكر السارية فقط، ويحسب الفارغ والإيراد والإشغال")]
    public async Task Occupancy_CountsIssuedOnly()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Drivers.Add(new Driver { FullName = "سائق أول", Phone = "0100", OfficeId = office.Id, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();
        var driverId = db.Drivers.Select(d => d.Id).First();

        var day = Fmt.ToCairo(now).Date;
        var trip = new Trip { Code = "T1", LineName = "سوهاج — رمسيس", DepartureAtUtc = Fmt.FromCairo(day.AddHours(20)),
            OfficeId = office.Id, SeatCapacity = 50, TicketPrice = 370m, BusNumber = "2616", DriverId = driverId,
            CreatedAtUtc = now, CreatedByUserId = owner.Id };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        for (var i = 1; i <= 3; i++)
            db.Tickets.Add(new Ticket { TicketNumber = $"K{i}", TripId = trip.Id, SeatNumber = i, PassengerName = $"راكب {i}",
                Price = 370m, Discount = 0m, BagAmount = 0m, PaidCash = 370m, OfficeId = office.Id,
                IssuedAtUtc = Fmt.FromCairo(day.AddHours(18)), IssuedByUserId = owner.Id, Status = TicketStatus.Issued });
        db.Tickets.Add(new Ticket { TicketNumber = "K9", TripId = trip.Id, SeatNumber = 9, PassengerName = "ملغى",
            Price = 370m, PaidCash = 370m, OfficeId = office.Id, IssuedAtUtc = Fmt.FromCairo(day.AddHours(18)),
            IssuedByUserId = owner.Id, Status = TicketStatus.Cancelled });
        await db.SaveChangesAsync();

        var svc = new EntityReportService(db, new SettingsService(db));
        var rows = await svc.OccupancyAsync(day, day);

        var row = Assert.Single(rows);
        Assert.Equal(50, row.Seats);
        Assert.Equal(3, row.Sold);          // الملغاة لا تُحسب
        Assert.Equal(0, row.Held);
        Assert.Equal(47, row.Empty);
        Assert.Equal(1110m, row.Revenue);
        Assert.Equal(6, row.Occupancy);      // 3/50 = 6٪
        Assert.Equal("سائق أول", row.Driver);
        Assert.Equal("2616", row.Bus);
    }
}
