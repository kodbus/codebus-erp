using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// عطل المالك على الحيّة (٢٧ ديسمبر): كل حافلة يختارها في «إنشاء رحلة» تُرفض برسالة
/// «هذه الحافلة تتبع مكتبًا آخر». السبب: الشرط كان يساوي مكتب الحافلة بمكتب الرحلة تمامًا،
/// ومن يملك صلاحية إنشاء الرحلات هو المالك والمدير وحدهما (كلاهما يرى كل المكاتب)، فكان المنع يصيب الكل.
/// القاعدة الصحيحة: من يرى كل المكاتب ينشئ بأي حافلة/سائق/مشرف؛ المنع يبقى لمن لا يرى مكتب الحافلة.
/// </summary>
public class CrossOfficeBusTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Office TripOffice, Bus ForeignBus, Driver ForeignDriver)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 7, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var tripOffice = new Office { Code = "T1", Name = "مكتب طهطا", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var otherOffice = new Office { Code = "T2", Name = "مكتب سوهاج", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(tripOffice, otherOffice);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "coOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = tripOffice.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "coOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-OTHER", SeatCapacity = 45, BusType = "مكيفة", OfficeId = otherOffice.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق المكتب الآخر", Phone = "01000000077", OfficeId = otherOffice.Id })).Value!;
        return (fx, db, tripOffice, bus, driver);
    }

    [Fact(DisplayName = "المالك ينشئ رحلة بحافلة تتبع مكتبًا آخر وبسائق مكتب آخر: تنجح")]
    public async Task Owner_Can_Create_Trip_With_Another_Office_Bus()
    {
        var (fx, db, tripOffice, foreignBus, foreignDriver) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var owner = await db.Users.FirstAsync(u => u.UserName == "coOwner");
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار");
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));

        var created = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← القصر", OriginCity = "طهطا", DestinationCity = "القصر",
            Date = "2026-12-28", Time = "07:00", BusNumber = foreignBus.Number, BusId = foreignBus.Id,
            DriverId = foreignDriver.Id, TicketPrice = 120m, OfficeId = tripOffice.Id, DurationMinutes = 180
        });

        Assert.True(created.Succeeded, created.Error);
        var stored = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == created.Value!.Id);
        Assert.Equal(foreignBus.Id, stored.BusId);
        Assert.Equal(tripOffice.Id, stored.OfficeId);
    }

    [Fact(DisplayName = "المدير أيضًا ينشئ رحلة بحافلة مكتب آخر: تنجح")]
    public async Task Manager_Can_Create_Trip_With_Another_Office_Bus()
    {
        var (fx, db, tripOffice, foreignBus, foreignDriver) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var manager = new AppUser { UserName = "coManager", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = tripOffice.Id };
        db.Users.Add(manager);
        await db.SaveChangesAsync();
        var actor = new Actor(manager.Id, manager.UserName, Role.Manager, "اختبار");
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));

        var created = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← القصر", OriginCity = "طهطا", DestinationCity = "القصر",
            Date = "2026-12-29", Time = "07:00", BusNumber = foreignBus.Number, BusId = foreignBus.Id,
            DriverId = foreignDriver.Id, TicketPrice = 120m, OfficeId = tripOffice.Id, DurationMinutes = 180
        });

        Assert.True(created.Succeeded, created.Error);
    }

    [Fact(DisplayName = "القفل: شرط الحافلة يقارن صلاحية المستخدم على مكتب الحافلة، لا مكتب الرحلة فقط")]
    public void Bus_Office_Guard_Checks_Actor_Access()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Core", "Services", "TripService.cs"));
        var src = File.ReadAllText(path);
        Assert.Contains("bus.OfficeId != office.Value.Id && !actor.CanAccessOffice(bus.OfficeId)", src);
        Assert.DoesNotContain("if (bus.OfficeId != office.Value.Id) return OperationResult<Trip>.Fail(\"هذه الحافلة تتبع مكتبًا آخر.\"", src);
        Assert.Contains("driver.OfficeId != office.Value.Id && !actor.CanAccessOffice(driver.OfficeId)", src);
    }
}
