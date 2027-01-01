using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الأوقات الفعلية للرحلة (أمر main ٢٨ ديسمبر):
/// يسجّلها المشرف أو المدير لا موظف الحجز، ولا يُقبل وصول قبل إقلاع،
/// والتأخير يُحسب من الفعلي مقابل المقرر ويظهر في مؤشر التزام السائق.
/// </summary>
public class TripActualTimesTests
{
    private static (TripService svc, CodeBus.Core.Data.CodeBusDbContext db, TestDb fx) Make()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc));
        var db = fx.CreateAsync().GetAwaiter().GetResult();
        var audit = new AuditService(db, fx.Clock);
        var svc = new TripService(db, fx.Clock, audit);
        return (svc, db, fx);
    }

    private static async Task<Trip> SeedTripAsync(CodeBus.Core.Data.CodeBusDbContext db, TestDb fx)
    {
        var office = new Office { Code = "TA", Name = "مكتب الأوقات الفعلية", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            OfficeId = office.Id,
            Code = "T-ACT-1", LineName = "طهطا - سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
            DepartureAtUtc = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc),
            ArrivalAtUtc = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc),
            BusNumber = "734", SeatCapacity = 49, TicketPrice = 50m, Status = TripStatus.Departed
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return trip;
    }

    [Fact(DisplayName = "الأوقات الفعلية: المشرف يسجّل الإقلاع والوصول، والتأخير يُحسب من المقرر")]
    public async Task Supervisor_Records_Actual_Times_And_Delay_Is_Computed()
    {
        var (svc, db, fx) = Make();
        await using var _fx = fx; await using var _db = db;
        var trip = await SeedTripAsync(db, fx);
        var supervisor = new Actor(5, "sup", Role.Supervisor, "مشرف");

        var dep = new DateTime(2026, 12, 28, 10, 25, 0, DateTimeKind.Utc);
        var arr = new DateTime(2026, 12, 28, 12, 40, 0, DateTimeKind.Utc);
        var res = await svc.SetActualTimesAsync(supervisor, trip.Id, dep, arr);
        Assert.True(res.Succeeded, res.Error);

        var saved = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Equal(dep, saved.DepartedAtUtc);
        Assert.Equal(arr, saved.ArrivedAtUtc);
        Assert.Equal(25, (int)Math.Round((saved.DepartedAtUtc!.Value - saved.DepartureAtUtc).TotalMinutes));
        Assert.Equal(40, (int)Math.Round((saved.ArrivedAtUtc!.Value - saved.ArrivalAtUtc).TotalMinutes));
    }

    [Fact(DisplayName = "الأوقات الفعلية: وصول قبل إقلاع مرفوض، وموظف الحجز ممنوع، والملغاة ممنوعة")]
    public async Task Arrival_Before_Departure_And_Employee_Are_Rejected()
    {
        var (svc, db, fx) = Make();
        await using var _fx = fx; await using var _db = db;
        var trip = await SeedTripAsync(db, fx);
        var supervisor = new Actor(5, "sup", Role.Supervisor, "مشرف");
        var clerk = new Actor(7, "clerk", Role.BookingClerk, "موظف حجز");

        var dep = new DateTime(2026, 12, 28, 10, 30, 0, DateTimeKind.Utc);
        var arr = new DateTime(2026, 12, 28, 10, 10, 0, DateTimeKind.Utc);
        var bad = await svc.SetActualTimesAsync(supervisor, trip.Id, dep, arr);
        Assert.False(bad.Succeeded);
        Assert.Equal("arrival_before_departure", bad.Code);

        var noDep = await svc.SetActualTimesAsync(supervisor, trip.Id, null, arr);
        Assert.False(noDep.Succeeded);
        Assert.Equal("arrival_before_departure", noDep.Code);

        var byClerk = await svc.SetActualTimesAsync(clerk, trip.Id, dep, null);
        Assert.False(byClerk.Succeeded);
        Assert.Equal("forbidden", byClerk.Code);

        var untouched = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Null(untouched.DepartedAtUtc);
        Assert.Null(untouched.ArrivedAtUtc);

        var tracked = await db.Trips.FirstAsync(t => t.Id == trip.Id);
        tracked.Status = TripStatus.Cancelled;
        await db.SaveChangesAsync();
        var cancelled = await svc.SetActualTimesAsync(supervisor, trip.Id, dep, null);
        Assert.False(cancelled.Succeeded);
        Assert.Equal("cancelled", cancelled.Code);
    }
}
