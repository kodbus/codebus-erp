using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة ب (أمر المالك ٢٨ ديسمبر): المصروف يُقيَّد على الحافلة والسائق والورشة،
/// وصرف الورشة في «اقتصاديات الأسطول» يجمع تذاكر الصيانة + المصروفات الموسومة بالورشة.
/// </summary>
public class ExpenseDimensionsTests
{
    [Fact(DisplayName = "ب٢: أبعاد المصروف تُحفظ وتظهر في صف الورشة مع التذاكر")]
    public async Task Expense_Dimensions_Reach_Workshop_Row()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "EX1", Name = "مكتب المصروف", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerEX", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerEX", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "EX-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = new Driver { FullName = "سائق المصروف", OfficeId = office.Id, IsActive = true };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var expenses = new ExpenseService(db, fx.Clock, audit);
        var r = await expenses.AddAsync(actor, office.Id, "صيانة", 450m, "قطع فرامل", bus.Id, null, driver.Id, "ورشة النور");
        Assert.True(r.Succeeded, r.Error);
        var saved = r.Value!;
        Assert.Equal(bus.Id, saved.BusId);
        Assert.Equal(driver.Id, saved.DriverId);
        Assert.Equal("ورشة النور", saved.Workshop);

        // سطر الورشة في الاقتصاديات يجمع المصروف
        var rep = FleetEconomicsService.Build(
            new[] { new Bus { Id = bus.Id, Number = bus.Number, OfficeId = office.Id, OdometerKm = 1000 } },
            Array.Empty<MaintenanceTicket>(), Array.Empty<Ticket>(), Array.Empty<Tire>(), Array.Empty<FuelLog>(),
            Array.Empty<Trip>(), new[] { saved }, new Dictionary<int, string>(),
            new Dictionary<string, decimal> { ["ورشة النور"] = 1000m }, fx.Clock.UtcNow);
        var row = Assert.Single(rep.Workshops);
        Assert.Equal("ورشة النور", row.Workshop);
        Assert.Equal(450m, row.Spend12m);
        Assert.Equal(-550m, row.Savings);  // الفرق = المصروف − العرض = 450 − 1000 (العرض أغلى ⇒ سالب)
    }
}
