using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الحماية (١): قفل الحساب بعد خمس محاولات دخول فاشلة — ١٥ دقيقة.</summary>
public class LoginLockoutTests
{
    private static async Task<(TestDb fixture, CodeBus.Core.Data.CodeBusDbContext db, AuthService auth, AppUser clerk, AppUser owner)> SetupAsync()
    {
        var fixture = new TestDb();
        var db = await fixture.CreateAsync();
        var office = new Office { Code = "OFF-77", Name = "مكتب القفل", IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = Fixtures.MakeUser("clerk-lock", Role.BookingClerk, "Passw0rd!2026", true, office.Id);
        var owner = Fixtures.MakeUser("owner-lock", Role.Owner);
        db.Users.AddRange(clerk, owner);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fixture.Clock);
        return (fixture, db, new AuthService(db, fixture.Clock, audit), clerk, owner);
    }

    [Fact(DisplayName = "خمس محاولات فاشلة تقفل الحساب ١٥ دقيقة")]
    public async Task FiveFailures_Lock()
    {
        var (fixture, db, auth, clerk, _) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        for (var i = 1; i <= AuthService.MaxFailedAttempts - 1; i++)
        {
            var r = await auth.LoginAsync(clerk.UserName, "wrong-pass");
            Assert.False(r.Succeeded);
            Assert.Equal("bad_credentials", r.Code);
        }
        var last = await auth.LoginAsync(clerk.UserName, "wrong-pass");
        Assert.False(last.Succeeded);
        Assert.Equal("locked", last.Code);

        var stored = await db.Users.AsNoTracking().FirstAsync(u => u.Id == clerk.Id);
        Assert.NotNull(stored.LockedUntilUtc);
        Assert.Equal(fixture.Clock.UtcNow.AddMinutes(AuthService.LockoutMinutes), stored.LockedUntilUtc!.Value);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "قفل حساب"));
    }

    [Fact(DisplayName = "كلمة المرور الصحيحة لا تفتح حسابًا مقفلًا")]
    public async Task CorrectPassword_RejectedWhileLocked()
    {
        var (fixture, db, auth, clerk, _) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++) await auth.LoginAsync(clerk.UserName, "wrong-pass");
        var r = await auth.LoginAsync(clerk.UserName, "Passw0rd!2026");
        Assert.False(r.Succeeded);
        Assert.Equal("locked", r.Code);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "محاولة دخول على حساب مقفل"));
    }

    [Fact(DisplayName = "بعد انتهاء مدة القفل يدخل بكلمة المرور الصحيحة ويُصفَّر العدّاد")]
    public async Task AfterLockExpires_LoginWorks()
    {
        var (fixture, db, auth, clerk, _) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++) await auth.LoginAsync(clerk.UserName, "wrong-pass");
        ((FixedClock)fixture.Clock).UtcNow = fixture.Clock.UtcNow.AddMinutes(AuthService.LockoutMinutes + 1);

        var r = await auth.LoginAsync(clerk.UserName, "Passw0rd!2026");
        Assert.True(r.Succeeded);
        var stored = await db.Users.AsNoTracking().FirstAsync(u => u.Id == clerk.Id);
        Assert.Null(stored.LockedUntilUtc);
        Assert.Equal(0, stored.FailedLoginCount);
    }

    [Fact(DisplayName = "الدخول الناجح قبل الخمسة يصفّر العدّاد فلا يُقفل بعدها")]
    public async Task SuccessResetsCounter()
    {
        var (fixture, db, auth, clerk, _) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        for (var i = 0; i < AuthService.MaxFailedAttempts - 1; i++) await auth.LoginAsync(clerk.UserName, "wrong-pass");
        Assert.True((await auth.LoginAsync(clerk.UserName, "Passw0rd!2026")).Succeeded);

        for (var i = 0; i < AuthService.MaxFailedAttempts - 1; i++)
        {
            var r = await auth.LoginAsync(clerk.UserName, "wrong-pass");
            Assert.Equal("bad_credentials", r.Code);
        }
        var stored = await db.Users.AsNoTracking().FirstAsync(u => u.Id == clerk.Id);
        Assert.Null(stored.LockedUntilUtc);
    }

    [Fact(DisplayName = "المالك يفتح القفل، والموظف لا يستطيع")]
    public async Task OwnerCanUnlock()
    {
        var (fixture, db, auth, clerk, owner) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++) await auth.LoginAsync(clerk.UserName, "wrong-pass");

        var clerkActor = new Actor(clerk.Id, clerk.UserName, Role.BookingClerk, "test");
        Assert.False((await auth.UnlockAsync(clerkActor, clerk.Id)).Succeeded);

        var ownerActor = new Actor(owner.Id, owner.UserName, Role.Owner, "test");
        var unlocked = await auth.UnlockAsync(ownerActor, clerk.Id);
        Assert.True(unlocked.Succeeded);
        Assert.True((await auth.LoginAsync(clerk.UserName, "Passw0rd!2026")).Succeeded);
    }

    [Fact(DisplayName = "اسم مستخدم غير موجود لا يُقفل ولا يُنشئ صفًا")]
    public async Task UnknownUser_NoLock()
    {
        var (fixture, db, auth, _, _) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        for (var i = 0; i < 7; i++)
        {
            var r = await auth.LoginAsync("ghost-user", "whatever");
            Assert.Equal("bad_credentials", r.Code);
        }
        Assert.Equal(2, await db.Users.CountAsync());
    }
}
