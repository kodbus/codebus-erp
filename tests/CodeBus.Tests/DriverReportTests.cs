using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تقرير أداء السائقين: رحلاته ومقاعده ومباعه وإيراده وأجره، ورحلات بلا سائق في سطر مستقل.</summary>
public class DriverReportTests
{
    [Fact(DisplayName = "تقرير السائقين: يجمع رحلات السائق وتذاكرها وإشغالها وأجره، ويفصل الرحلات بلا سائق")]
    public async Task DriverReport_GroupsTripsAndTickets()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Drivers.AddRange(
            new Driver { FullName = "سائق أول", Phone = "0100", OfficeId = office.Id, IsActive = true, CreatedAtUtc = now },
            new Driver { FullName = "سائق بلا رحلات", Phone = "0101", OfficeId = office.Id, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();
        var driver = db.Drivers.First(d => d.FullName == "سائق أول");

        var day = Fmt.ToCairo(now).Date;
        var trip1 = new Trip { Code = "T1", LineName = "خط", DepartureAtUtc = Fmt.FromCairo(day.AddHours(10)), OfficeId = office.Id,
            SeatCapacity = 50, TicketPrice = 100m, DriverId = driver.Id, DriverPay = 150m, CreatedAtUtc = now, CreatedByUserId = owner.Id };
        var trip2 = new Trip { Code = "T2", LineName = "خط", DepartureAtUtc = Fmt.FromCairo(day.AddHours(14)), OfficeId = office.Id,
            SeatCapacity = 50, TicketPrice = 100m, CreatedAtUtc = now, CreatedByUserId = owner.Id };   // بلا سائق
        db.Trips.AddRange(trip1, trip2);
        await db.SaveChangesAsync();

        db.Tickets.AddRange(
            new Ticket { TicketNumber = "K1", TripId = trip1.Id, SeatNumber = 1, PassengerName = "أ", Price = 100m, PaidCash = 100m, OfficeId = office.Id, IssuedAtUtc = Fmt.FromCairo(day.AddHours(9)), IssuedByUserId = owner.Id },
            new Ticket { TicketNumber = "K2", TripId = trip1.Id, SeatNumber = 2, PassengerName = "ب", Price = 100m, PaidCash = 100m, OfficeId = office.Id, IssuedAtUtc = Fmt.FromCairo(day.AddHours(9)), IssuedByUserId = owner.Id },
            new Ticket { TicketNumber = "K3", TripId = trip2.Id, SeatNumber = 1, PassengerName = "ج", Price = 100m, PaidCash = 100m, OfficeId = office.Id, IssuedAtUtc = Fmt.FromCairo(day.AddHours(13)), IssuedByUserId = owner.Id });
        await db.SaveChangesAsync();

        var svc = new EntityReportService(db, new SettingsService(db));
        var report = await svc.DriversAsync(day, day);

        var row = report.Rows.Single(r => r.Name == "سائق أول");
        Assert.Equal(1, row.Trips);
        Assert.Equal(50, row.Seats);
        Assert.Equal(2, row.Sold);
        Assert.Equal(4, row.Occupancy);          // 2 من 50 = 4٪
        Assert.Equal(200m, row.Revenue);
        Assert.Equal(150m, row.Pay);
        Assert.Equal(0, report.Rows.Single(r => r.Name == "سائق بلا رحلات").Trips);

        Assert.NotNull(report.Unallocated);
        Assert.Equal(1, report.Unallocated!.Trips);
        Assert.Equal(100m, report.Unallocated.Revenue);
    }
}
