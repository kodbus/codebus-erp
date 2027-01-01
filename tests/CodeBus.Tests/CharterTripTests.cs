using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٦٥: الرحلة الخاصة مستقلة عن الخارجية، لا تُباع مقاعدها للجمهور، ولا تغيّر أي رحلة قائمة.</summary>
public class CharterTripTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-charter-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task Charter_is_its_own_flag_and_closes_public_booking()
    {
        using var db = Db();
        var office = new Office { Code = "A", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "test", office.Id);
        var trips = new TripService(db, new Clock(), new AuditService(db, new Clock()));
        var fleet = new FleetService(db, new Clock(), new AuditService(db, new Clock()));
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-CH1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-CH2", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver1 = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق١", Phone = "01000000001", OfficeId = office.Id })).Value!;
        var driver2 = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق٢", Phone = "01000000002", OfficeId = office.Id })).Value!;

        var normal = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "سوهاج ← القاهرة", OriginCity = "سوهاج", DestinationCity = "القاهرة",
            Date = "2026-12-26", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver1.Id, TicketPrice = 300m, OfficeId = office.Id
        });
        Assert.True(normal.Succeeded, normal.Error);

        var charter = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "رحلة نادي", OriginCity = "سوهاج", DestinationCity = "الأقصر",
            Date = "2026-12-27", Time = "08:00", BusNumber = bus2.Number, BusId = bus2.Id, DriverId = driver2.Id, TicketPrice = 0m, OfficeId = office.Id,
            IsCharter = true, IsExternal = false, CharterEntity = "نادي سوهاج"
        });
        Assert.True(charter.Succeeded, charter.Error);

        var normalRow = await db.Trips.SingleAsync(t => t.Id == normal.Value!.Id);
        var charterRow = await db.Trips.SingleAsync(t => t.Id == charter.Value!.Id);

        Assert.False(normalRow.IsCharter);          // الرحلة العادية لم تتغيّر
        Assert.Null(normalRow.CharterEntity);       // ولا يُكتب لها جهة مستأجرة
        Assert.True(charterRow.IsCharter);
        Assert.False(charterRow.IsExternal);        // مستقلة عن الخارجية
        Assert.Equal("نادي سوهاج", charterRow.CharterEntity);
        Assert.False(charterRow.Bookable);          // لا تُباع مقاعدها للجمهور

        // تصفية «رحلات خاصة» تُرجع الخاصة وحدها.
        var onlyCharter = await trips.SearchAsync(new TripQuery { Charter = true }, actor);
        Assert.Single(onlyCharter);
        Assert.Equal(charter.Value!.Id, onlyCharter[0].Id);

        var all = await trips.SearchAsync(new TripQuery(), actor);
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task Charter_and_external_can_be_combined()
    {
        using var db = Db();
        var office = new Office { Code = "B", Name = "مكتب٢", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner2", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner2", Role.Owner, "test", office.Id);
        var trips = new TripService(db, new Clock(), new AuditService(db, new Clock()));
        var fleet2 = new FleetService(db, new Clock(), new AuditService(db, new Clock()));
        var bus3 = (await fleet2.CreateBusAsync(actor, new CreateBusRequest { Number = "B-CH3", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver3 = (await fleet2.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق٣", Phone = "01000000003", OfficeId = office.Id })).Value!;
        var r = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "رحلة خاصة خارجية", OriginCity = "سوهاج", DestinationCity = "الإسكندرية",
            Date = "2026-12-28", Time = "06:00", BusNumber = bus3.Number, BusId = bus3.Id, DriverId = driver3.Id, TicketPrice = 0m, OfficeId = office.Id,
            IsCharter = true, IsExternal = true, CharterEntity = "شركة"
        });
        Assert.True(r.Succeeded, r.Error);
        var row = await db.Trips.SingleAsync(t => t.Id == r.Value!.Id);
        Assert.True(row.IsCharter);
        Assert.True(row.IsExternal);
    }
}
