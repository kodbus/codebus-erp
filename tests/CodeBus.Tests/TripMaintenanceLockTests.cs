using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ١٧ من منظومة الصيانة (أمر المالك ٢٨ ديسمبر): الحافلة التي عليها تذكرة صيانة مفتوحة
/// أو قيد العمل تُقفل في قائمة الرحلات ولا تُسند، والإقفال ينتهي وحده بإغلاق التذكرة.
/// </summary>
public class TripMaintenanceLockTests
{
    [Fact(DisplayName = "١٧: لا إسناد لحافلة تحت الصيانة — وبعد إغلاق التذكرة تُسند")]
    public async Task Bus_Under_Maintenance_Cannot_Be_Assigned()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 1, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "TL1", Name = "مكتب القفل", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerTL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerTL", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);

        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "TL-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = new Driver { FullName = "سائق القفل", OfficeId = office.Id, IsActive = true };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var trips = new TripService(db, fx.Clock, audit);
        var maint = new MaintenanceTicketService(db, fx.Clock, audit);

        CreateTripRequest Request() => new()
        {
            LineName = "القاهرة — الإسكندرية", OriginCity = "القاهرة", DestinationCity = "الإسكندرية",
            TicketPrice = 150m, DurationMinutes = 180, Date = "2026-12-29", Time = "08:00",
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id
        };

        // ١) تذكرة مفتوحة على الحافلة → الإسناد يُرفض بسبب واضح
        var ticket = (await maint.CreateAsync(actor, new MaintenanceTicketService.TicketInput { BusId = bus.Id, FaultType = "فرامل", Workshop = "ورشة النور" })).Value!;
        var denied = await trips.CreateAsync(actor, Request());
        Assert.False(denied.Succeeded);
        Assert.Equal("bus_under_maintenance", denied.Code);
        Assert.Contains("تحت الصيانة", denied.Error);

        // ٢) قيد العمل أيضًا تُقفل
        await maint.StartAsync(actor, ticket.Id);
        var denied2 = await trips.CreateAsync(actor, Request());
        Assert.False(denied2.Succeeded);
        Assert.Equal("bus_under_maintenance", denied2.Code);

        // ٣) بعد إغلاق التذكرة بسبب مكتوب → الإسناد يمرّ
        var closed = await maint.CloseAsync(actor, ticket.Id, "تم إصلاح الفرامل وتجربتها");
        Assert.True(closed.Succeeded, closed.Error);
        var ok = await trips.CreateAsync(actor, Request());
        Assert.True(ok.Succeeded, ok.Error);
    }
}
