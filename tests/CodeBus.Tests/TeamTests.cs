using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٥٣: فريق بمدير، وإلحاق موظفين به وإخراجهم منه.</summary>
public class TeamTests
{
    [Fact(DisplayName = "الفرق: يُنشأ بمدير، ويُلحق به الموظفون، ويُخرج الموظف منه")]
    public async Task Team_Create_Assign_Remove()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Employees.AddRange(
            new Employee { FullName = "محمد سعد", Job = "كاشير", Salary = 5000m, IsActive = true, CreatedAtUtc = now },
            new Employee { FullName = "ألفت", Job = "محاسبة", Salary = 6000m, IsActive = true, CreatedAtUtc = now });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var teams = new TeamService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var emps = db.Employees.OrderBy(e => e.Id).ToList();

        var created = await teams.SaveAsync(actor, 0, "فريق الكاشير", emps[1].Id, "فرع سوهاج");
        Assert.True(created.Succeeded, created.Error);
        Assert.Equal("فريق الكاشير", created.Value!.Name);

        Assert.True((await teams.AssignAsync(actor, emps[0].Id, created.Value.Id)).Succeeded);
        var list = await teams.ListAsync();
        Assert.Single(list);
        Assert.Equal(1, list[0].Members);
        Assert.Equal("ألفت", list[0].Manager);

        Assert.True((await teams.AssignAsync(actor, emps[0].Id, 0)).Succeeded);   // إخراج
        Assert.Equal(0, (await teams.ListAsync())[0].Members);

        Assert.False((await teams.SaveAsync(actor, 0, "x", null, null)).Succeeded);          // اسم قصير
        Assert.False((await teams.AssignAsync(actor, emps[0].Id, 9999)).Succeeded);          // فريق غير موجود
    }
}
