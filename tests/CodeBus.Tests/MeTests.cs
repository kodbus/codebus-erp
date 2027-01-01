using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// بوابة الموظف `/Me` — بطاقة «عليّ اليوم» (البند ٦٨) و«يوميّتي» (الفكرة ٣).
/// كان هذا الجزء بلا اختبار مقفول، فأُضيف هنا: الربط الصحيح للسائق/المشرف بحساب المستخدم،
/// والتذاكر والطلبات، وأن من لا ربط له لا يرى شيئًا.
/// </summary>
public class MeTests
{
    private sealed record Ctx(TestDb Fx, CodeBusDbContext Db, MyDayService Svc, AppUser User, Office Office, Trip Trip);

    private static async Task<Ctx> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OM1", Name = "مكتب البوابة", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "driver1", FullName = "سائق", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var driver = new Driver { FullName = "سائق مرتبط", OfficeId = office.Id, UserId = user.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "R-ME-1", LineName = "خط البوابة", OriginCity = "سوهاج", DestinationCity = "أسيوط",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(3), BusNumber = "7", SeatCapacity = 40,
            DriverId = driver.Id, OfficeId = office.Id, CreatedByUserId = user.Id
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return new Ctx(fx, db, new MyDayService(db, fx.Clock), user, office, trip);
    }

    [Fact(DisplayName = "«رحلاتي» تُربط بالسائق عبر Drivers.UserId لا بمطابقة معرّف المستخدم بمعرّف السائق")]
    public async Task Trips_Are_Matched_Through_Driver_User_Link()
    {
        var c = await SetupAsync();
        await using var _fx = c.Fx; await using var _db = c.Db;

        var day = await c.Svc.BuildAsync(c.User.Id);
        Assert.Single(day.Trips);
        Assert.Equal("R-ME-1", day.Trips[0].Code);
        Assert.Equal("سائق", day.Trips[0].Role);

        // حساب آخر بلا ربط: لا يرى رحلات غيره
        var other = new AppUser { UserName = "other1", FullName = "آخر", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = c.Fx.Clock.UtcNow, OfficeId = c.Office.Id };
        c.Db.Users.Add(other); await c.Db.SaveChangesAsync();
        var otherDay = await c.Svc.BuildAsync(other.Id);
        Assert.Empty(otherDay.Trips);
    }

    [Fact(DisplayName = "«تذاكري اليوم» و«طلباتي المعلّقة» يُعدّان للمستخدم وحده")]
    public async Task Tickets_And_Pending_Requests_Are_Scoped_To_The_User()
    {
        var c = await SetupAsync();
        await using var _fx = c.Fx; await using var _db = c.Db;

        c.Db.Tickets.Add(new Ticket
        {
            TicketNumber = "T-ME-1", PassengerName = "راكب", Price = 100m, SeatNumber = 1,
            IssuedAtUtc = c.Fx.Clock.UtcNow, Status = TicketStatus.Issued,
            TripId = c.Trip.Id, OfficeId = c.Office.Id, IssuedByUserId = c.User.Id
        });
        c.Db.Tickets.Add(new Ticket
        {
            TicketNumber = "T-ME-2", PassengerName = "راكب ملغى", Price = 50m, SeatNumber = 2,
            IssuedAtUtc = c.Fx.Clock.UtcNow, Status = TicketStatus.Cancelled,
            TripId = c.Trip.Id, OfficeId = c.Office.Id, IssuedByUserId = c.User.Id
        });
        c.Db.ApprovalRequests.Add(new ApprovalRequest
        {
            Kind = "disbursement", Title = "طلب صرف", Amount = 150m, OfficeId = c.Office.Id,
            RequestedByUserId = c.User.Id, RequestedByName = "سائق", RequestedAtUtc = c.Fx.Clock.UtcNow,
            Status = "pending", Reference = "REF-1"
        });
        await c.Db.SaveChangesAsync();

        var day = await c.Svc.BuildAsync(c.User.Id);
        Assert.Equal(1, day.TicketsIssued);      // الملغاة لا تُعدّ
        Assert.Equal(100m, day.TicketsTotal);
        Assert.Equal(1, day.PendingRequests);
    }

    [Fact(DisplayName = "«يوميّتي»: سطور المستخدم في اليوم فقط، بالترتيب الزمني، ولا سطور غيره")]
    public async Task MyDay_Returns_Own_Rows_In_Order()
    {
        var c = await SetupAsync();
        await using var _fx = c.Fx; await using var _db = c.Db;

        var audit = new AuditService(c.Db, c.Fx.Clock);
        var owner = new Actor(c.User.Id, c.User.UserName, Role.Owner, "اختبار", c.Office.Id);
        audit.Log(owner, "أول عمل", "Test", "1", "تفصيل أول");
        audit.Log(owner, "ثاني عمل", "Test", "2", "تفصيل ثانٍ");
        await c.Db.SaveChangesAsync();

        var rows = await c.Svc.ForUserAsync(c.User.Id);
        Assert.Equal(2, rows.Count);
        Assert.Equal("أول عمل", rows[0].Action);
        Assert.Equal("ثاني عمل", rows[1].Action);

        var none = await c.Svc.ForUserAsync(c.User.Id, new DateTime(2020, 1, 1));
        Assert.Empty(none);
    }
}
