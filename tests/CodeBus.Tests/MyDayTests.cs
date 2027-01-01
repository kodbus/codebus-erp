using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٦٨: «يوميتي» — رحلات المستخدم كسائق/مشرف وتذاكره وطلباته المعلّقة.</summary>
public class MyDayTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-myday-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task Shows_my_trips_my_tickets_and_pending_requests_only()
    {
        using var db = Db();
        var office = new Office { Code = "A", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var me = new AppUser { UserName = "driver1", FullName = "سائق", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        var other = new AppUser { UserName = "other", FullName = "آخر", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.AddRange(me, other); await db.SaveChangesAsync();
        var driver = new Driver { FullName = "سائق", Phone = "0100", OfficeId = office.Id, UserId = me.Id };
        var bus = new Bus { Number = "B1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id };
        db.Drivers.Add(driver); db.Buses.Add(bus); await db.SaveChangesAsync();

        var today = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
        var mine = new Trip { Code = "T-MINE", LineName = "خطي", DepartureAtUtc = today, OfficeId = office.Id, BusId = bus.Id, BusNumber = bus.Number, DriverId = driver.Id, SeatCapacity = 40, CreatedAtUtc = DateTime.UtcNow };
        var notMine = new Trip { Code = "T-OTHER", LineName = "خط آخر", DepartureAtUtc = today, OfficeId = office.Id, BusNumber = "B2", SeatCapacity = 40, CreatedAtUtc = DateTime.UtcNow };
        db.Trips.AddRange(mine, notMine); await db.SaveChangesAsync();

        db.Tickets.Add(new Ticket { TicketNumber = "K1", TripId = mine.Id, SeatNumber = 1, PassengerName = "راكب", Price = 300m, PaidAmount = 300m, OfficeId = office.Id, IssuedByUserId = me.Id, IssuedAtUtc = today, Status = TicketStatus.Issued });
        db.Tickets.Add(new Ticket { TicketNumber = "K2", TripId = mine.Id, SeatNumber = 2, PassengerName = "راكب٢", Price = 200m, PaidAmount = 200m, OfficeId = office.Id, IssuedByUserId = other.Id, IssuedAtUtc = today, Status = TicketStatus.Issued });
        await db.SaveChangesAsync();

        var employee = new Employee { FullName = "سائق", OfficeId = office.Id, Salary = 5000, UserId = me.Id };
        db.Employees.Add(employee); await db.SaveChangesAsync();
        db.EmployeeLeaves.Add(new EmployeeLeave { EmployeeId = employee.Id, FromDate = "2027-01-05", ToDate = "2027-01-06", Status = "pending" });
        await db.SaveChangesAsync();

        var day = await new MyDayService(db, new Clock()).BuildAsync(me.Id);
        Assert.Single(day.Trips);
        Assert.Equal("T-MINE", day.Trips[0].Code);
        Assert.Equal("سائق", day.Trips[0].Role);
        Assert.Equal(2, day.Trips[0].Sold);          // مبيع الرحلة كلها لا تذاكري وحدها
        Assert.Equal(1, day.TicketsIssued);          // تذكرتي أنا فقط
        Assert.Equal(300m, day.TicketsTotal);
        Assert.Equal(1, day.PendingRequests);
    }
}
