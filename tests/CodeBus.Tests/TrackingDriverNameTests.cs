using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٣٠ ديسمبر: اسم سائق الرحلة في بطاقة الباص على صفحة التتبع بجانب السرعة.
/// الاسم من سائق الرحلة كما هو مسجَّل، وإن لم يكن للرحلة سائق يظهر «بلا سائق مسجَّل» بلا اختراع اسم.
/// </summary>
public class TrackingDriverNameTests
{
    [Fact(DisplayName = "التتبع: اسم السائق كما هو مسجَّل، وبلا سائق ⇒ «بلا سائق مسجَّل»")]
    public async Task Driver_Name_Resolved_From_Trip()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "TR1", Name = "مكتب تتبع", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var driver = new Driver { FullName = "سيد التتبع", Phone = "01111112222", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Drivers.Add(driver); await db.SaveChangesAsync();
        var svc = new TrackingService(db, fx.Clock);

        Assert.Equal("سيد التتبع", await svc.TripDriverNameAsync(driver.Id));      // الاسم كما هو مسجَّل
        Assert.Equal(TrackingService.NoDriverLabel, await svc.TripDriverNameAsync(null));   // رحلة بلا سائق
        Assert.Equal(TrackingService.NoDriverLabel, await svc.TripDriverNameAsync(9999));   // سائق محذوف
        Assert.Equal("بلا سائق مسجَّل", TrackingService.NoDriverLabel);
    }
}
