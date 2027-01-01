using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>المشرفون: الاسم والهاتف مطلوبان، ولا تكرار، والإدارة للمالك وحده.</summary>
public class SupervisorTests
{
    [Fact(DisplayName = "المشرفون: إضافة صحيحة، رفض الناقص والمكرر، ومنع غير المالك")]
    public async Task Supervisors_AddAndValidate()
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
        var service = new SupervisorService(db, fx.Clock, audit);
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var clerkActor = new Actor(owner.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);

        Assert.False((await service.AddAsync(clerkActor, "محمد علي", "01025025018", office.Id, 0m)).Succeeded);
        Assert.False((await service.AddAsync(ownerActor, "مح", "01025025018", office.Id, 0m)).Succeeded);
        Assert.False((await service.AddAsync(ownerActor, "محمد علي", "123", office.Id, 0m)).Succeeded);

        var added = await service.AddAsync(ownerActor, "محمد علي", "01025025018", office.Id, 500m);
        Assert.True(added.Succeeded, added.Error);
        Assert.False((await service.AddAsync(ownerActor, "محمد علي", "01025025018", office.Id, 0m)).Succeeded);

        var second = await service.AddAsync(ownerActor, "احمد السيد", "01025025017", office.Id, 0m);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(2, (await service.ListAsync()).Count);

        Assert.True((await service.ToggleAsync(ownerActor, second.Value!.Id, false)).Succeeded);
        Assert.Single(await service.ListAsync(activeOnly: true));

        Assert.True((await service.UpdateAsync(ownerActor, added.Value!.Id, "محمد علي حسن", "01025025018", office.Id, 600m)).Succeeded);
        Assert.Equal(600m, (await service.ListAsync()).Single(s => s.Id == added.Value!.Id).Pay);
    }
}
