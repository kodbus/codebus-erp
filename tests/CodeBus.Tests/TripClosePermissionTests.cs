using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل قرار المالك ٢٨ ديسمبر: إغلاق الرحلة (الذي يقطع التعامل قبل الساعة ٢) للمالك والمدير فقط؛
/// لا يراه المشرف ولا موظف الحجز، ولا يُقبل طلبهما لو أُرسل مباشرة.
/// </summary>
public class TripClosePermissionTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "صلاحية إغلاق الرحلة: المالك والمدير فقط")]
    public void Only_Owner_And_Manager_Can_Close()
    {
        Assert.True(Permissions.Has(Role.Owner, Capability.ChangeTripStatus));
        Assert.True(Permissions.Has(Role.Manager, Capability.ChangeTripStatus));
        Assert.False(Permissions.Has(Role.Supervisor, Capability.ChangeTripStatus));
        Assert.False(Permissions.Has(Role.BookingClerk, Capability.ChangeTripStatus));
        Assert.False(Permissions.Has(Role.Accountant, Capability.ChangeTripStatus));
    }

    [Fact(DisplayName = "المشرف لا يستطيع إغلاق الرحلة حتى لو أرسل الطلب مباشرة")]
    public async Task Supervisor_Cannot_Close_Trip()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 0, 30, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CLS", Name = "مكتب الإغلاق", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerCLS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var sup = new AppUser { UserName = "supCLS", FullName = "مشرف", PasswordHash = "x", Role = Role.Supervisor, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(owner, sup);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "ownerCLS", Role.Owner, "اختبار", office.Id);
        var supActor = new Actor(sup.Id, "supCLS", Role.Supervisor, "اختبار", office.Id);

        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(ownerActor, new CreateBusRequest { Number = "CLS-500", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(ownerActor, new CreateDriverRequest { FullName = "سائق الإغلاق", Phone = "01000000999", OfficeId = office.Id })).Value!;
        var trips = new TripService(db, fx.Clock, audit);
        var created = await trips.CreateAsync(ownerActor, new CreateTripRequest
        {
            LineName = "القاهرة - أسيوط",
            OriginCity = "القاهرة",
            DestinationCity = "أسيوط",
            Date = "2026-12-28",
            Time = "20:00",
            SeatCapacity = 49,
            TicketPrice = 100m,
            OfficeId = office.Id,
            BusId = bus.Id,
            BusNumber = bus.Number,
            DriverId = driver.Id
        });
        Assert.True(created.Succeeded, created.Error);

        var denied = await trips.CloseTripAsync(supActor, created.Value!.Id);
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);

        var allowed = await trips.CloseTripAsync(ownerActor, created.Value.Id);
        Assert.True(allowed.Succeeded, allowed.Error);
    }

    [Fact(DisplayName = "زر الإغلاق محروس في المتحكم ويظهر لصاحب الصلاحية فقط")]
    public void Close_Action_Is_Guarded_And_Button_Hidden()
    {
        var ctl = Read("Controllers", "TripsController.cs");
        var idx = ctl.IndexOf("public async Task<IActionResult> Close(", StringComparison.Ordinal);
        Assert.True(idx > 0);
        var before = ctl.Substring(Math.Max(0, idx - 400), 400);
        Assert.Contains("RequireCapability(Capability.ChangeTripStatus)", before);

        var view = Read("Views", "Trips", "Details.cshtml");
        Assert.Contains("@if (Model.CanChangeStatus && trip.Status != TripStatus.Completed", view);
        Assert.Contains("إغلاق الرحلة", view);
    }
}
