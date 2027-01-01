using CodeBus.Core.Domain;
using CodeBus.Core.Security;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>حسابا المالك محميان: لا تعطيل، ولا تغيير كلمة مرور من غيره، ويغيّر هو كلمته بنفسه.</summary>
public class OwnerProtectionTests
{
    private static AppUser User(int id, string name, string? email, Role role) => new()
    {
        Id = id, UserName = name, Email = email, FullName = "مستخدم " + id,
        PasswordHash = PasswordHasher.Hash("TestPass@2026"), Role = role, IsActive = true
    };

    [Fact(DisplayName = "بريد المالك محمي: لا يُعطَّل ولا يضع له غيره كلمة مرور، ويغيّر كلمته بنفسه")]
    public async Task OwnerAccount_IsProtected()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        db.Users.AddRange(
            User(1, "owner@example.com", "owner@example.com", Role.Owner),
            User(2, "owner@example.com", "owner@example.com", Role.Owner),
            User(3, "manager", "manager@codebus.app", Role.Manager));
        await db.SaveChangesAsync();

        var auth = new AuthService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var manager = new Actor(3, "manager", Role.Manager, "اختبار");
        var owner = new Actor(1, "owner@example.com", Role.Owner, "اختبار");

        Assert.True(OwnerGuard.IsProtected(await db.Users.FirstAsync(u => u.Id == 1)));
        Assert.True(OwnerGuard.IsProtected(await db.Users.FirstAsync(u => u.Id == 2)));
        Assert.False(OwnerGuard.IsProtected(await db.Users.FirstAsync(u => u.Id == 3)));

        var disable = await auth.SetActiveAsync(owner, 2, false);
        Assert.False(disable.Succeeded);

        var otherPassword = await auth.SetPasswordAsync(owner, 2, "NewPass@2026");
        Assert.False(otherPassword.Succeeded);

        var selfChange = await auth.ChangeOwnPasswordAsync(owner, "TestPass@2026", "NewPass@2027");
        Assert.True(selfChange.Succeeded, selfChange.Error);
    }
}
