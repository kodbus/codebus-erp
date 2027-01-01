using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>أسعار المحطات: تُحفظ على الخط وتُقرأ صحيحة، والقيمة الفارغة تُفرّغها، وغير المالك يُرفض.</summary>
public class RouteFaresTests
{
    [Fact(DisplayName = "أسعار المحطات: الحفظ والقراءة والإفراغ ورفض غير المالك")]
    public async Task Fares_SaveReadClear_AndPermissions()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;

        var s1 = new Station { Name = "طهطا", IsActive = true };
        var s2 = new Station { Name = "المراغة", IsActive = true };
        var s3 = new Station { Name = "سوهاج", IsActive = true };
        db.Stations.AddRange(s1, s2, s3);
        await db.SaveChangesAsync();

        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = now };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();

        var service = new RouteService(db, new AuditService(db, fx.Clock));
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var clerkActor = new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار");

        var route = await service.AddAsync(ownerActor, s1.Id, s3.Id, 370m, 120, 2.5m);
        Assert.True(route.Succeeded, route.Error);
        var id = route.Value!.Id;

        // المحطات الافتراضية من/إلى
        var stops = RouteService.ParseStops(route.Value!);
        Assert.Equal(new[] { s1.Id, s3.Id }, stops.ToArray());

        // حفظ سعر محطة وسطى
        var saved = await service.SaveFaresAsync(ownerActor, id, new Dictionary<int, decimal> { [s2.Id] = 250m, [s1.Id] = 370m });
        Assert.True(saved.Succeeded, saved.Error);
        var reloaded = (await service.RawListAsync()).First(r => r.Id == id);
        var fares = RouteService.ParseFares(reloaded);
        Assert.Equal(370m, fares[s1.Id]);
        Assert.Equal(250m, fares[s2.Id]);

        // غير المالك يُرفض ولا يغيّر شيئًا
        var denied = await service.SaveFaresAsync(clerkActor, id, new Dictionary<int, decimal> { [s2.Id] = 1m });
        Assert.False(denied.Succeeded);
        Assert.Equal(250m, RouteService.ParseFares((await service.RawListAsync()).First(r => r.Id == id))[s2.Id]);

        // الإفراغ يعيد البيع لسعر الرحلة
        var cleared = await service.SaveFaresAsync(ownerActor, id, new Dictionary<int, decimal>());
        Assert.True(cleared.Succeeded, cleared.Error);
        Assert.Empty(RouteService.ParseFares((await service.RawListAsync()).First(r => r.Id == id)));
    }
}
