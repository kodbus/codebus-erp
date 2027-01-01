using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// صورة إيصال الإيداع مع تسليم الوردية (البند ٤ من الدفعة الأولى): تُحفظ مع سجل الوردية،
/// وتظهر في كشف الوردية، والإقفال بلا صورة يبقى يعمل كما هو.
/// </summary>
public class ShiftDepositPhotoTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, ShiftService Svc, Actor Owner, Office Office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "DP", Name = "مكتب الإيداع", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "dpOwner", FullName = "الحاج محمود", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var svc = new ShiftService(db, new TreasuryService(db, fx.Clock, audit), audit, fx.Clock);
        return (fx, db, svc, new Actor(owner.Id, "dpOwner", Role.Owner, "اختبار", office.Id), office);
    }

    [Fact(DisplayName = "إقفال بصورة إيصال إيداع: تُحفظ مع الوردية وتظهر في كشفها")]
    public async Task Close_With_Deposit_Photo_Saves_It()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        var closed = await svc.CloseAsync(office.Id, 500m, "تسليم كامل", null, null, owner, default,
            "deposit-abc.jpg", "إيداع بنك 12345");
        Assert.True(closed.Succeeded, closed.Error);

        var shift = await svc.CurrentAsync(office.Id);
        Assert.Null(shift);
        var history = await svc.HistoryAsync(office.Id);
        Assert.Single(history);
        Assert.Equal("deposit-abc.jpg", await svc.DepositPhotoAsync(history[0].Id));
    }

    [Fact(DisplayName = "إقفال بلا صورة يبقى يعمل، ولا صورة تُسجَّل")]
    public async Task Close_Without_Photo_Still_Works()
    {
        var (fx, db, svc, owner, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        Assert.True((await svc.OpenAsync(office.Id, 0m, owner)).Succeeded);
        Assert.True((await svc.CloseAsync(office.Id, 0m, null, null, null, owner)).Succeeded);
        var history = await svc.HistoryAsync(office.Id);
        Assert.Single(history);
        Assert.Null(await svc.DepositPhotoAsync(history[0].Id));
    }
}
