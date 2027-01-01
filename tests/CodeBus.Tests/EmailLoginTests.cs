using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الدخول بالبريد الإلكتروني أو باسم المستخدم — كلاهما لنفس الحساب.</summary>
public class EmailLoginTests
{
    [Fact(DisplayName = "الدخول بالبريد الإلكتروني يعمل، واسم المستخدم يبقى يعمل")]
    public async Task Login_AcceptsEmailAndUserName()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        db.Users.Add(new AppUser
        {
            UserName = "owner",
            Email = "owner@codebus.app",
            FullName = "المالك",
            PasswordHash = CodeBus.Core.Security.PasswordHasher.Hash("TestPass@2026"),
            Role = Role.Owner,
            IsActive = true,
            CreatedAtUtc = fixture.Clock.UtcNow
        });
        await db.SaveChangesAsync();

        var auth = new AuthService(db, fixture.Clock, new AuditService(db, fixture.Clock));

        var byEmail = await auth.LoginAsync("Owner@CodeBus.app", "TestPass@2026");
        Assert.True(byEmail.Succeeded, byEmail.Error);

        var byName = await auth.LoginAsync("owner", "TestPass@2026");
        Assert.True(byName.Succeeded, byName.Error);

        var wrong = await auth.LoginAsync("owner@codebus.app", "خطأ");
        Assert.False(wrong.Succeeded);
    }
}
