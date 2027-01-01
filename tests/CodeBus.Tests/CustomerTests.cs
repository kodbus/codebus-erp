using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>العملاء والمواقف: اسم وهاتف مطلوبان، ولا تكرار، والموقف يُربط بالعميل.</summary>
public class CustomerTests
{
    [Fact(DisplayName = "العملاء: إضافة صحيحة بالموقف، رفض الناقص والمكرر، وإضافة موقف")]
    public async Task Customers_AddWithStation()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var service = new CustomerService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار", office.Id);

        var station = await service.AddStationAsync(actor, "طهطا", "سوهاج");
        Assert.True(station.Succeeded, station.Error);
        Assert.False((await service.AddStationAsync(actor, "طهطا", "سوهاج")).Succeeded);

        Assert.False((await service.AddAsync(actor, "حم", "01098558440", station.Value!.Id, null)).Succeeded);
        Assert.False((await service.AddAsync(actor, "حمدي احمد", "123", station.Value!.Id, null)).Succeeded);

        var added = await service.AddAsync(actor, "حمدي احمد محمد الكودي", "01098558440", station.Value!.Id, "عميل دائم");
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal("طهطا", added.Value!.StationName);
        Assert.Equal(office.Id, added.Value!.OfficeId);

        Assert.False((await service.AddAsync(actor, "حمدي احمد محمد الكودي", "01098558440", station.Value!.Id, null)).Succeeded);

        var found = await service.CustomersAsync("01098558440");
        Assert.Single(found);

        // دمج عميلين مكررين: يبقى الهدف ويُوقف المصدر ويختفي من القائمة
        var dup = await service.AddAsync(actor, "حمدي الكودي", "01098558440", station.Value!.Id, null);
        Assert.True(dup.Succeeded, dup.Error);
        Assert.Equal(2, (await service.CustomersAsync(null)).Count);
        Assert.False((await service.MergeAsync(actor, dup.Value!.Id, dup.Value!.Id)).Succeeded);
        Assert.True((await service.MergeAsync(actor, dup.Value!.Id, added.Value!.Id)).Succeeded);
        Assert.Single(await service.CustomersAsync(null));

        Assert.True((await service.UpdateAsync(actor, added.Value!.Id, "حمدي احمد الكودي", "01098558441", null, null)).Succeeded);
        var updated = (await service.CustomersAsync(null)).Single(c => c.Id == added.Value!.Id);
        Assert.Equal("01098558441", updated.Phone);
        Assert.Null(updated.StationId);
    }
}
