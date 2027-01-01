using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الخطوط: موقفان مختلفان، ولا تكرار، والأجرة غير سالبة، والإدارة للمالك.</summary>
public class RouteTests
{
    [Fact(DisplayName = "الخطوط: إضافة صحيحة بين موقفين، ورفض نفس الموقف والتكرار وغير المالك")]
    public async Task Routes_AddAndValidate()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var customers = new CustomerService(db, fx.Clock, audit);
        var routes = new RouteService(db, audit);
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var clerkActor = new Actor(owner.Id, "clerk", Role.BookingClerk, "اختبار");

        var a = await customers.AddStationAsync(ownerActor, "طهطا", "سوهاج");
        var b = await customers.AddStationAsync(ownerActor, "سوهاج", "سوهاج");
        Assert.True(a.Succeeded && b.Succeeded);

        Assert.False((await routes.AddAsync(clerkActor, a.Value!.Id, b.Value!.Id, 50m, 0, 0)).Succeeded);
        Assert.False((await routes.AddAsync(ownerActor, a.Value!.Id, a.Value!.Id, 50m, 0, 0)).Succeeded);
        Assert.False((await routes.AddAsync(ownerActor, a.Value!.Id, b.Value!.Id, -1m, 0, 0)).Succeeded);

        var added = await routes.AddAsync(ownerActor, a.Value!.Id, b.Value!.Id, 50m, 40, 1m);
        Assert.True(added.Succeeded, added.Error);
        Assert.False((await routes.AddAsync(ownerActor, a.Value!.Id, b.Value!.Id, 60m, 40, 1m)).Succeeded);

        var list = await routes.ListAsync();
        Assert.Single(list);
        Assert.Equal("طهطا", list[0].From);
        Assert.Equal("سوهاج", list[0].To);
        Assert.Equal(50m, list[0].Fare);
    }
}
