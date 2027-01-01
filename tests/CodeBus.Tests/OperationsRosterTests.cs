using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ١٩ — جدول تشغيل المركبات والسائقين: وردية كل مركبة وسائق في اليوم،
/// ومن هو متاح، وتنبيه التعارض عند اجتماع موعدين لنفس المركبة أو نفس السائق.
/// </summary>
public class OperationsRosterTests
{
    [Fact(DisplayName = "جدول التشغيل: ورديات المركبات والسائقين، المتاح، وتعارض المواعيد")]
    public async Task Roster_Shows_Shifts_Idle_And_Conflicts()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OR", Name = "مكتب التشغيل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerOR", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerOR", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);

        var bus1 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "R-101", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "R-202", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق الجدول", Phone = "01000000666", OfficeId = office.Id })).Value!;

        var day = Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd");
        var t1 = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = day, Time = "09:00", BusNumber = bus1.Number, BusId = bus1.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var t2 = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = day, Time = "18:00", BusNumber = bus1.Number, BusId = bus1.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;

        var ops = new OperationsService(db, trips, fx.Clock);
        var clean = await ops.RosterAsync(actor, day);
        Assert.Equal(2, clean.Vehicles.Count);
        Assert.Equal(2, clean.Drivers.Count);
        Assert.Equal(0, clean.Conflicts);
        Assert.Contains(bus2.Number, clean.IdleVehicles);

        // نجعل الرحلة الثانية تبدأ قبل وصول الأولى: تعارض مركبة وتعارض سائق معًا
        var second = await db.Trips.FirstAsync(t => t.Id == t2.Id);
        second.DepartureAtUtc = t1.DepartureAtUtc.AddMinutes(30);
        second.ArrivalAtUtc = second.DepartureAtUtc.AddHours(2);
        await db.SaveChangesAsync();

        var clash = await ops.RosterAsync(actor, day);
        Assert.Equal(1, clash.Conflicts);
        Assert.All(clash.Vehicles.Where(v => v.BusNumber == bus1.Number), v => Assert.True(v.Conflict));
        Assert.All(clash.Drivers.Where(d => d.DriverName == driver.FullName), d => Assert.True(d.Conflict));
        Assert.Contains(bus2.Number, clash.IdleVehicles); // الحافلة الثانية بقيت بلا وردية
    }
}
