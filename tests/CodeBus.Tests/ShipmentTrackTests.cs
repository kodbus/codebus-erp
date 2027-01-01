using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تتبع الشحنة برابط عام (أمر المالك ٢٥ ديسمبر): رمز ثابت لكل شحنة، صفحة عامة تعرض الحالة
/// ومحطتيها وعدد الطرود فقط — بلا اسم أو رقم هاتف أو مبلغ.
/// </summary>
public class ShipmentTrackTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, ShipmentService Svc, Actor Owner, Shipment Shipment)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SH", Name = "مكتب الشحن", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "shOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var from = new Station { Name = "طهطا", IsActive = true };
        var to = new Station { Name = "رمسيس", IsActive = true };
        db.Stations.AddRange(from, to);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "shOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var svc = new ShipmentService(db, fx.Clock, audit);
        var added = await svc.AddAsync(actor, "مرسل الشحنة", "01000000111", "مستلم الشحنة", "01000000222",
            3, 250m, false, from.Id, to.Id, "كسر قابل للكسر", default);
        Assert.True(added.Succeeded, added.Error);
        return (fx, db, svc, actor, added.Value!);
    }

    [Fact(DisplayName = "رمز التتبع ثابت للشحنة، والصفحة العامة تعرض الحالة بلا اسم أو رقم أو مبلغ")]
    public async Task Token_Is_Stable_And_Public_View_Hides_Personal_Data()
    {
        var (fx, db, svc, owner, shipment) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var first = await svc.TrackTokenAsync(owner, shipment.Id);
        Assert.True(first.Succeeded, first.Error);
        var again = await svc.TrackTokenAsync(owner, shipment.Id);
        Assert.Equal(first.Value, again.Value);
        Assert.Equal(24, first.Value!.Length);

        var view = await svc.TrackAsync(first.Value);
        Assert.NotNull(view);
        Assert.Equal(shipment.Code, view!.Code);
        Assert.Equal("مسجّلة", view.StatusName);
        Assert.Equal("طهطا", view.FromStation);
        Assert.Equal("رمسيس", view.ToStation);
        Assert.Equal(3, view.Pieces);
        // لا بيانات شخصية ولا مبالغ في العرض العام
        var text = string.Join("|", new[] { view.Code, view.StatusName, view.FromStation, view.ToStation, view.OfficeName });
        Assert.DoesNotContain("مرسل الشحنة", text);
        Assert.DoesNotContain("01000000111", text);
        Assert.DoesNotContain("250", text);
    }

    [Fact(DisplayName = "رمز غير معروف يرجع لا شيء، والرمز لا يظهر في كود الشحنة نفسه")]
    public async Task Unknown_Token_Returns_Null()
    {
        var (fx, db, svc, owner, shipment) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        Assert.Null(await svc.TrackAsync("does-not-exist"));
        Assert.Null(await svc.TrackAsync(""));
        var token = (await svc.TrackTokenAsync(owner, shipment.Id)).Value!;
        Assert.DoesNotContain(shipment.Code, token);
    }
}
