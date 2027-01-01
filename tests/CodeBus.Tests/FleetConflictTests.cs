using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>منع تعارض الحافلة والسائق: لا رحلتان متداخلتان بنفس الحافلة أو نفس السائق.</summary>
public class FleetConflictTests
{
    private static CreateTripRequest Trip(int officeId, int busId, int driverId, string date, string time, int minutes = 180)
        => new()
        {
            LineName = "خط اختباري",
            OriginCity = "القاهرة",
            DestinationCity = "طنطا",
            Date = date,
            Time = time,
            DurationMinutes = minutes,
            BusId = busId,
            DriverId = driverId,
            OfficeId = officeId,
            TicketPrice = 90m
        };

    [Fact(DisplayName = "نفس الحافلة في رحلتين متداخلتين: الثانية تُرفض برسالة واضحة")]
    public async Task SameBus_Overlapping_IsRejected()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        var clash = await trips.CreateAsync(owner, Trip(ids.OfficeId, ids.BusId, ids.DriverId, "2026-12-25", "09:00"));
        Assert.False(clash.Succeeded);
        Assert.Equal("resource_conflict", clash.Code);
        Assert.Contains("مشغولة", clash.Error);
        Assert.Equal(2, await db.Trips.CountAsync());
    }

    [Fact(DisplayName = "نفس السائق مع حافلة أخرى في وقت متداخل: يُرفض")]
    public async Task SameDriver_Overlapping_IsRejected()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        var extraBus = new Bus { Number = "777", SeatCapacity = 30, BusType = "عادية", OfficeId = ids.OfficeId, IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Buses.Add(extraBus);
        await db.SaveChangesAsync();

        var clash = await trips.CreateAsync(owner, Trip(ids.OfficeId, extraBus.Id, ids.DriverId, "2026-12-25", "10:00"));
        Assert.False(clash.Succeeded);
        Assert.Equal("resource_conflict", clash.Code);
        Assert.Contains("مشغول", clash.Error);
    }

    [Fact(DisplayName = "نفس الحافلة والسائق في وقت لا يتداخل: يُقبل، وبعد إلغاء الرحلة الأولى أيضًا")]
    public async Task SameResources_NonOverlapping_IsAllowed()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        var later = await trips.CreateAsync(owner, Trip(ids.OfficeId, ids.BusId, ids.DriverId, "2026-12-25", "14:00"));
        Assert.True(later.Succeeded, later.Error);

        var overlapping = await trips.CreateAsync(owner, Trip(ids.OfficeId, ids.BusId, ids.DriverId, "2026-12-25", "08:30"));
        Assert.False(overlapping.Succeeded);

        Assert.True((await trips.ChangeStatusAsync(owner, ids.TripId, TripStatus.Cancelled)).Succeeded);
        var afterCancel = await trips.CreateAsync(owner, Trip(ids.OfficeId, ids.BusId, ids.DriverId, "2026-12-25", "08:30"));
        Assert.True(afterCancel.Succeeded, afterCancel.Error);
    }

    [Fact(DisplayName = "المالك ينشئ بحافلة وسائق مكتب آخر (طلب المالك ٢٧ ديسمبر)، والمدير يُقيَّد بمكتبه تلقائيًا، والموظف بلا صلاحية إنشاء")]
    public async Task CrossOfficeOrMissingResources_AreRejected()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        // عطل الحيّة ٢٧ ديسمبر: كان المالك يُمنع من حافلة مكتب آخر. الآن يمرّ لأنه يرى كل المكاتب.
        var otherOfficeBus = await trips.CreateAsync(owner, Trip(ids.OfficeId, ids.Bus2Id, ids.DriverId, "2027-01-10", "08:00"));
        Assert.True(otherOfficeBus.Succeeded, otherOfficeBus.Error);

        var otherOfficeDriver = await trips.CreateAsync(owner, Trip(ids.OfficeId, ids.BusId, ids.Driver2Id, "2027-01-10", "10:00"));
        Assert.True(otherOfficeDriver.Succeeded, otherOfficeDriver.Error);

        // الموظف الذي لا يرى إلا مكتبه: لا يملك صلاحية إنشاء رحلة أصلًا.
        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        var clerkTry = await trips.CreateAsync(clerk, Trip(ids.OfficeId, ids.Bus2Id, ids.DriverId, "2027-01-12", "08:00"));
        Assert.Equal("forbidden", clerkTry.Code);

        var managerActor = ids.As(ids.ManagerId, "manager", Role.Manager, ids.OfficeId);
        var managerWithoutOffice = await trips.CreateAsync(managerActor,
            new CreateTripRequest { LineName = "خط بلا مكتب", OriginCity = "القاهرة", DestinationCity = "طنطا", Date = "2027-01-11", Time = "08:00", BusId = ids.BusId, DriverId = ids.DriverId, DurationMinutes = 120, TicketPrice = 50m, OfficeId = null });
        Assert.Equal("office_required", managerWithoutOffice.Code);

        var managerWithOffice = await trips.CreateAsync(managerActor,
            new CreateTripRequest { LineName = "خط بمكتب", OriginCity = "القاهرة", DestinationCity = "طنطا", Date = "2027-01-11", Time = "08:00", BusId = ids.BusId, DriverId = ids.DriverId, DurationMinutes = 120, TicketPrice = 50m, OfficeId = ids.OfficeId });
        Assert.True(managerWithOffice.Succeeded, managerWithOffice.Error);
        Assert.Equal(ids.OfficeId, managerWithOffice.Value!.OfficeId);
    }
}
