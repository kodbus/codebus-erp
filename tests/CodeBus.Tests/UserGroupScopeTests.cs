using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مجموعات المستخدمين بنطاق مكاتب (أمر المالك ٢٥ ديسمبر): عضو المجموعة النشطة يعمل على مكاتبها فقط،
/// ومن بلا مجموعة يبقى على سلوكه، والمالك لا يُقيَّد، والتعطيل يُرجع السلوك السابق.
/// </summary>
public class UserGroupScopeTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office A, Office B, Office C, Actor Owner,
        AppUser Clerk, UserGroupService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var a = new Office { Code = "GA", Name = "مكتب أ", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var b = new Office { Code = "GB", Name = "مكتب ب", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var c = new Office { Code = "GC", Name = "مكتب ج", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(a, b, c);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "grOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = a.Id };
        var clerk = new AppUser { UserName = "grClerk", FullName = "موظف المجموعة", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = a.Id };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return new Fx(fx, db, a, b, c, new Actor(owner.Id, "grOwner", Role.Owner, "اختبار", a.Id), clerk,
            new UserGroupService(db, audit, fx.Clock));
    }

    [Fact(DisplayName = "عضو مجموعة نشطة: نطاقه مكاتب المجموعة فقط، ولا يدخل مكتبًا خارجها")]
    public async Task Member_Scope_Is_Group_Offices()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var created = await f.Svc.CreateAsync(f.Owner, "مجموعة الصعيد");
        Assert.True(created.Succeeded, created.Error);
        var gid = created.Value;
        Assert.True((await f.Svc.AddOfficeAsync(f.Owner, gid, f.A.Id)).Succeeded);
        Assert.True((await f.Svc.AddOfficeAsync(f.Owner, gid, f.B.Id)).Succeeded);
        Assert.True((await f.Svc.AssignUserAsync(f.Owner, gid, f.Clerk.Id)).Succeeded);

        var scope = await UserGroupService.ScopeForUserAsync(f.Ctx, f.Clerk.Id);
        Assert.Equal(new[] { f.A.Id, f.B.Id }.OrderBy(x => x), scope.OrderBy(x => x));
        Assert.DoesNotContain(f.C.Id, scope);
    }

    [Fact(DisplayName = "من بلا مجموعة: نطاقه فارغ (يبقى على سلوكه الحالي)")]
    public async Task User_Without_Group_Has_No_Group_Scope()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var created = await f.Svc.CreateAsync(f.Owner, "مجموعة أخرى");
        Assert.True(created.Succeeded, created.Error);
        Assert.True((await f.Svc.AddOfficeAsync(f.Owner, created.Value, f.C.Id)).Succeeded);

        Assert.Empty(await UserGroupService.ScopeForUserAsync(f.Ctx, f.Clerk.Id));
    }

    [Fact(DisplayName = "تعطيل المجموعة يُرجع العضو لسلوكه السابق، والمالك لا يُضاف لمجموعة")]
    public async Task Deactivate_Restores_Default_And_Owner_Refused()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var created = await f.Svc.CreateAsync(f.Owner, "مجموعة مؤقتة");
        var gid = created.Value;
        Assert.True((await f.Svc.AddOfficeAsync(f.Owner, gid, f.B.Id)).Succeeded);
        Assert.True((await f.Svc.AssignUserAsync(f.Owner, gid, f.Clerk.Id)).Succeeded);
        Assert.NotEmpty(await UserGroupService.ScopeForUserAsync(f.Ctx, f.Clerk.Id));

        Assert.True((await f.Svc.SetActiveAsync(f.Owner, gid, false)).Succeeded);
        Assert.Empty(await UserGroupService.ScopeForUserAsync(f.Ctx, f.Clerk.Id));

        // المالك لا يُقيَّد بمجموعة
        var ownerRow = await f.Ctx.Users.AsNoTracking().FirstAsync(u => u.Role == Role.Owner);
        var refused = await f.Svc.AssignUserAsync(f.Owner, gid, ownerRow.Id);
        Assert.False(refused.Succeeded);
        Assert.Equal("owner_not_allowed", refused.Code);
    }

    [Fact(DisplayName = "المكاتب لا تتكرر في المجموعة، والاسم لا يتكرر، والإزالة تعمل")]
    public async Task Duplicates_And_Removal()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var gid = (await f.Svc.CreateAsync(f.Owner, "مجموعة")).Value;
        Assert.Equal("duplicate", (await f.Svc.CreateAsync(f.Owner, "مجموعة")).Code);
        Assert.True((await f.Svc.AddOfficeAsync(f.Owner, gid, f.A.Id)).Succeeded);
        Assert.Equal("duplicate", (await f.Svc.AddOfficeAsync(f.Owner, gid, f.A.Id)).Code);
        Assert.Single(await f.Svc.GroupOfficesAsync(gid));

        Assert.True((await f.Svc.RemoveOfficeAsync(f.Owner, gid, f.A.Id)).Succeeded);
        Assert.Empty(await f.Svc.GroupOfficesAsync(gid));
    }
}
