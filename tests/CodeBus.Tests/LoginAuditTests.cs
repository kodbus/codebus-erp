using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بند الحماية ٤: تسجيل كل دخول بجهازه ووقته، بلا أي جزء من كلمة المرور.</summary>
public class LoginAuditTests
{
    private static async Task<(TestDb fixture, CodeBus.Core.Data.CodeBusDbContext db, AuthService auth, AppUser clerk)> SetupAsync()
    {
        var fixture = new TestDb();
        var db = await fixture.CreateAsync();
        var office = new Office { Code = "OFF-88", Name = "مكتب السجل", IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = Fixtures.MakeUser("clerk-log", Role.BookingClerk, "Nile2026Bus!", true, office.Id);
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var auth = new AuthService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        return (fixture, db, auth, clerk);
    }

    [Fact(DisplayName = "الدخول الناجح يُسجَّل بالجهاز والوقت والنتيجة")]
    public async Task Success_Is_Recorded()
    {
        var (fixture, db, auth, clerk) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        var r = await auth.LoginAsync(clerk.UserName, "Nile2026Bus!", "41.33.10.5 | Chrome/120", default, "41.33.10.5");
        Assert.True(r.Succeeded);

        var row = await db.LoginAudits.AsNoTracking().SingleAsync();
        Assert.True(row.Success);
        Assert.Equal("نجاح", row.Outcome);
        Assert.Equal("41.33.10.5", row.Ip);
        Assert.Contains("Chrome", row.Device);
        Assert.Equal(fixture.Clock.UtcNow, row.AtUtc);
        Assert.Equal(clerk.Id, row.UserId);
    }

    [Fact(DisplayName = "المحاولة الفاشلة تُسجَّل بسببها، والاسم غير الموجود يُسجَّل أيضًا")]
    public async Task Failures_Are_Recorded()
    {
        var (fixture, db, auth, clerk) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        await auth.LoginAsync(clerk.UserName, "wrong-one", "1.2.3.4 | Firefox", default, "1.2.3.4");
        await auth.LoginAsync("ghost-user", "whatever", "9.9.9.9 | Edge", default, "9.9.9.9");

        var rows = await db.LoginAudits.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("كلمة خاطئة", rows[0].Outcome);
        Assert.Equal("اسم غير موجود", rows[1].Outcome);
        Assert.All(rows, r => Assert.False(r.Success));
    }

    [Fact(DisplayName = "لا يُكتب أي جزء من كلمة المرور في سجل الدخول")]
    public async Task No_Password_In_Log()
    {
        var (fixture, db, auth, clerk) = await SetupAsync();
        await using var _f = fixture; await using var _d = db;

        await auth.LoginAsync(clerk.UserName, "Nile2026Bus!", "5.5.5.5 | Chrome", default, "5.5.5.5");
        await auth.LoginAsync(clerk.UserName, "SecretGuess123", "5.5.5.5 | Chrome", default, "5.5.5.5");

        foreach (var row in await db.LoginAudits.AsNoTracking().ToListAsync())
        {
            Assert.DoesNotContain("Nile2026Bus!", row.Outcome + row.Device + row.UserName + row.Ip);
            Assert.DoesNotContain("SecretGuess123", row.Outcome + row.Device + row.UserName + row.Ip);
        }
    }
}
