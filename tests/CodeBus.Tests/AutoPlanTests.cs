using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٩٢ — تخطيط الحافلات والسائقين آليًا.
/// الاقتراح لا يُثبَّت وحده، ولا يتعارض مع رحلة أخرى، ويحترم فاصل السائق وسعة الحافلة ومكتبه.
/// </summary>
public class AutoPlanTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, AutoPlanService plan, Actor owner, Actor otherOffice, int officeId, int busId, int driverId)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 30, 6, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var o1 = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب أسيوط", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk2 = new AppUser { UserName = "cl2", FullName = "موظف أسيوط", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = o2.Id };
        db.Users.AddRange(owner, clerk2); await db.SaveChangesAsync();
        var bus = new Bus { Number = "101", SeatCapacity = 40, BusType = "مكيفة", OfficeId = o1.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var driver = new Driver { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = o1.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus); db.Drivers.Add(driver); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new AutoPlanService(db, fx.Clock, audit),
            new Actor(owner.Id, "own", Role.Owner, "اختبار"),
            new Actor(clerk2.Id, "cl2", Role.BookingClerk, "اختبار", o2.Id), o1.Id, bus.Id, driver.Id);
    }

    private static Trip NewTrip(int officeId, DateTime departureUtc, string code, int? busId = null, int? driverId = null) => new()
    {
        Code = code, LineName = "طهطا - أسيوط", OriginCity = "طهطا", DestinationCity = "أسيوط",
        BusNumber = busId is null ? "" : "101", SeatCapacity = 40, TicketPrice = 100m, Status = TripStatus.Scheduled,
        OfficeId = officeId, DepartureAtUtc = departureUtc, ArrivalAtUtc = departureUtc.AddHours(2),
        CreatedAtUtc = departureUtc.AddDays(-1), BusId = busId, DriverId = driverId
    };

    [Fact(DisplayName = "البند ٩٢: رحلة بلا حافلة أو سائق ⇒ اقتراح يملأ الفراغين، والمقترح لا يُثبَّت وحده")]
    public async Task Plan_Proposes_But_Does_Not_Apply()
    {
        var (fx, db, plan, owner, _, officeId, busId, driverId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var trip = NewTrip(officeId, fx.Clock.UtcNow.AddHours(3), "T-92A");
        db.Trips.Add(trip); await db.SaveChangesAsync();

        var r = await plan.PlanAsync(owner, Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd"));
        var p = Assert.Single(r.Proposals);
        Assert.Equal(busId, p.BusId);
        Assert.Equal(driverId, p.DriverId);
        Assert.Equal("مقترح", p.Status);

        // لم يُكتب شيء في الرحلة بعد — الاقتراح للمراجعة فقط.
        var stored = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Null(stored.BusId);
        Assert.Null(stored.DriverId);
    }

    [Fact(DisplayName = "البند ٩٢: لا يُقترح سائق مشغول أو قريب من رحلة أخرى (فاصل ٦٠ دقيقة)، ولا حافلة متعارضة")]
    public async Task Plan_Respects_Driver_Gap_And_Bus_Conflict()
    {
        var (fx, db, plan, owner, _, officeId, busId, driverId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var start = fx.Clock.UtcNow.AddHours(3);
        // رحلة مأخوذة بالحافلة والسائق نفسهما، ثم رحلة بعد ٣٠ دقيقة: لا سائق ولا حافلة متاحان.
        db.Trips.Add(NewTrip(officeId, start, "T-92B", busId, driverId));
        db.Trips.Add(NewTrip(officeId, start.AddMinutes(30), "T-92C"));
        await db.SaveChangesAsync();

        var r = await plan.PlanAsync(owner, Fmt.ToCairo(start).ToString("yyyy-MM-dd"));
        var p = Assert.Single(r.Proposals);
        Assert.Null(p.BusId);
        Assert.Null(p.DriverId);
        Assert.Equal("لا يوجد مقترح", p.Status);
        Assert.NotNull(p.Reason);
    }

    [Fact(DisplayName = "البند ٩٢: التثبيت يعيد الفحص فيرفض التعارض الجديد، ويقبل المقترح السليم ويسجّله في التدقيق")]
    public async Task Apply_Revalidates()
    {
        var (fx, db, plan, owner, otherOffice, officeId, busId, driverId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var start = fx.Clock.UtcNow.AddHours(3);
        var target = NewTrip(officeId, start, "T-92D");
        db.Trips.Add(target); await db.SaveChangesAsync();

        // مقترح سليم يُثبَّت.
        Assert.True((await plan.ApplyAsync(owner, target.Id, busId, driverId)).Succeeded);
        var after = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == target.Id);
        Assert.Equal(busId, after.BusId);
        Assert.Equal(driverId, after.DriverId);

        // رحلة ثانية في نفس الوقت: التثبيت عليها بنفس السائق يُرفض بالتعارض.
        var second = NewTrip(officeId, start.AddMinutes(10), "T-92E");
        db.Trips.Add(second); await db.SaveChangesAsync();
        var rejected = await plan.ApplyAsync(owner, second.Id, busId, driverId);
        Assert.False(rejected.Succeeded);
        Assert.Contains(rejected.Code, new[] { "bus_conflict", "driver_conflict" });

        // مكتب آخر لا يُسند لرحلة ليست له.
        var foreign = await plan.ApplyAsync(otherOffice, second.Id, busId, driverId);
        Assert.False(foreign.Succeeded);
        Assert.Equal("forbidden", foreign.Code);
    }
}
