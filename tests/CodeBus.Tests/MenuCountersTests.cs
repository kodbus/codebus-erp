using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٧١ (طلب المالك ٢٤ ديسمبر): عدّادات بنود القائمة — تُحسب من بيانات حقيقية،
/// وتختفي إذا كانت صفرًا، ولا تظهر إلا لمن يملك صلاحية رؤية البند.
/// </summary>
public class MenuCountersTests
{
    private static Actor Owner(CodeBusDbContext db, int? officeId = null)
    {
        var u = db.Users.First(x => x.Role == Role.Owner);
        return new Actor(u.Id, u.UserName, Role.Owner, "اختبار", officeId);
    }

    [Fact(DisplayName = "بلا بيانات: كل العدّادات صفر بلا أخطاء")]
    public async Task Empty_Means_Zero()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var counters = await scope.ServiceProvider.GetRequiredService<MenuCountersService>().GetAsync(Owner(db));
        Assert.Equal(0, counters.Approvals);
        Assert.Equal(0, counters.Cancellations);
        Assert.Equal(0, counters.Operations);
        Assert.Equal(0, counters.Holds);
    }

    [Fact(DisplayName = "الحجوزات المؤقتة: يُعدّ الساري فقط، والمنتهي لا يُعدّ")]
    public async Task Holds_Count_Only_Active()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
        var fleet = scope.ServiceProvider.GetRequiredService<FleetService>();
        var trips = scope.ServiceProvider.GetRequiredService<TripService>();
        var holds = scope.ServiceProvider.GetRequiredService<HoldService>();
        var countersSvc = scope.ServiceProvider.GetRequiredService<MenuCountersService>();

        var office = new Office { Code = "MC", Name = "مكتب العدّاد", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var actor = Owner(db, office.Id);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-MC1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق عدّاد", Phone = "01000000999", OfficeId = office.Id })).Value!;
        var departure = clock.UtcNow.AddHours(6);
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "سوهاج ← رمسيس", OriginCity = "سوهاج", DestinationCity = "رمسيس",
            Date = Fmt.ToCairo(departure).ToString("yyyy-MM-dd"), Time = Fmt.ToCairo(departure).ToString("HH:mm"),
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 300m, OfficeId = office.Id
        })).Value!;

        var active = await holds.CreateAsync(trip.Id, 1, "حاجز ساري", "01000000111", 15, actor);
        Assert.True(active.Succeeded, active.Error);
        var expired = await holds.CreateAsync(trip.Id, 2, "حاجز منتهٍ", "01000000222", 15, actor);
        Assert.True(expired.Succeeded, expired.Error);
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE TicketHolds SET ExpiresAtUtc = {0} WHERE SeatNumber = 2",
            clock.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd HH:mm:ss"));

        Assert.Equal(1, await countersSvc.ActiveHoldsAsync(actor));
        var counters = await countersSvc.GetAsync(actor);
        Assert.Equal(1, counters.Holds);
    }

    [Fact(DisplayName = "موظف بلا صلاحية خزينة: لا عدّادات إطلاقًا")]
    public async Task Clerk_Sees_No_Counters()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var clerk = new Actor(9999, "clerk", Role.BookingClerk, "اختبار", 1);
        var counters = await scope.ServiceProvider.GetRequiredService<MenuCountersService>().GetAsync(clerk);
        Assert.Equal(MenuCountersService.Counters.None, counters);
    }
}
