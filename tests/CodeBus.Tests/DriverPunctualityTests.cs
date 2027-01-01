using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مؤشر التزام السائق (أمر المالك ٢٥ ديسمبر): يُحسب من وقت الانطلاق الفعلي،
/// في الموعد = تأخير ≤ ١٥ دقيقة، والرحلات الملغاة تُعدّ وتُعرض ولا تُحسب في النسبة.
/// </summary>
public class DriverPunctualityTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Owner, Driver DriverA, Driver DriverB);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "DP", Name = "مكتب الالتزام", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "dpOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "dpOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var a = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق ملتزم", Phone = "01000000333", OfficeId = office.Id })).Value!;
        var b = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق متأخر", Phone = "01000000444", OfficeId = office.Id })).Value!;
        return new Fx(fx, db, office, actor, a, b);
    }

    private static async Task<int> AddTripAsync(Fx f, Driver driver, string date, string time, TripStatus status,
        DateTime? departedAt, string line = "طهطا ← رمسيس")
    {
        var bus = await f.Ctx.Buses.AsNoTracking().FirstOrDefaultAsync(x => x.OfficeId == f.Office.Id);
        if (bus is null)
        {
            var fleet = new FleetService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock));
            bus = (await fleet.CreateBusAsync(f.Owner, new CreateBusRequest { Number = "B-DP1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = f.Office.Id })).Value!;
        }
        var departure = DateTime.SpecifyKind(DateTime.Parse($"{date}T{time}:00"), DateTimeKind.Utc);
        var trip = new Trip
        {
            Code = "R-DP-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            LineName = line, OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = departure, ArrivalAtUtc = departure.AddHours(3),
            BusNumber = bus.Number, BusId = bus.Id, SeatCapacity = 40, TicketPrice = 400m,
            Status = status, OfficeId = f.Office.Id, DriverId = driver.Id, CreatedAtUtc = f.Db.Clock.UtcNow,
            DepartedAtUtc = departedAt
        };
        f.Ctx.Trips.Add(trip);
        await f.Ctx.SaveChangesAsync();
        return trip.Id;
    }

    [Fact(DisplayName = "الملتزم: انطلاق في الموعد ⇒ ١٠٠٪ · المتأخر: ٣٠ دقيقة ⇒ ٠٪ ومتوسط ٣٠")]
    public async Task Commitment_Percent_And_Average_Delay()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var onTime = DateTime.SpecifyKind(new DateTime(2026, 12, 20, 20, 5, 0), DateTimeKind.Utc);
        await AddTripAsync(f, f.DriverA, "2026-12-20", "20:00", TripStatus.Departed, onTime);
        await AddTripAsync(f, f.DriverA, "2026-12-21", "20:00", TripStatus.Departed, onTime.AddDays(1));

        var late = DateTime.SpecifyKind(new DateTime(2026, 12, 22, 20, 30, 0), DateTimeKind.Utc);
        await AddTripAsync(f, f.DriverB, "2026-12-22", "20:00", TripStatus.Departed, late);

        var rows = await new DriverPunctualityService(f.Ctx).BuildAsync(
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), f.Office.Id);

        var a = rows.Single(r => r.DriverName == "سائق ملتزم");
        Assert.Equal(2, a.Departed);
        Assert.Equal(2, a.OnTime);
        Assert.Equal(100, a.CommitmentPercent);
        Assert.Equal(5m, a.AvgDelayMinutes);

        var b = rows.Single(r => r.DriverName == "سائق متأخر");
        Assert.Equal(1, b.Departed);
        Assert.Equal(0, b.OnTime);
        Assert.Equal(1, b.Late);
        Assert.Equal(0, b.CommitmentPercent);
        Assert.Equal(30m, b.AvgDelayMinutes);
    }

    [Fact(DisplayName = "الرحلات التي لم يُسجَّل انطلاقها لا تُحسب لها ولا عليها، والملغاة تُعدّ")]
    public async Task Not_Departed_And_Cancelled()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        await AddTripAsync(f, f.DriverA, "2026-12-23", "20:00", TripStatus.Scheduled, null);
        await AddTripAsync(f, f.DriverA, "2026-12-24", "20:00", TripStatus.Cancelled, null);
        await AddTripAsync(f, f.DriverA, "2026-12-25", "20:00", TripStatus.Departed,
            DateTime.SpecifyKind(new DateTime(2026, 12, 25, 20, 10, 0), DateTimeKind.Utc));

        var rows = await new DriverPunctualityService(f.Ctx).BuildAsync(
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), f.Office.Id);
        var a = rows.Single();
        Assert.Equal(3, a.Trips);
        Assert.Equal(1, a.Departed);
        Assert.Equal(1, a.Cancelled);
        Assert.Equal(100, a.CommitmentPercent);
    }
}
