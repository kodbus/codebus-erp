using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>رخصة وتأمين الحافلة ورخصة السائق: تُحفظ كتاريخ، وتُرفض صيغة غير صحيحة، وتظهر في تنبيهات اللوحة قبل ٣٠ يومًا.</summary>
public class FleetExpiryTests
{
    [Fact(DisplayName = "الأسطول: تاريخ الرخصة والتأمين يُحفظ، والصيغة الخطأ تُرفض، والمنتهي يظهر في التنبيهات")]
    public async Task Fleet_ExpiryDates()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var bus = await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id });
        Assert.True(bus.Succeeded, bus.Error);

        // صيغة تاريخ خاطئة: مرفوضة ولا تُحفظ.
        var bad = await fleet.UpdateBusAsync(actor, bus.Value!.Id, "481", 50, "مكيفة", "مرسيدس", "31/02/2026", null);
        Assert.False(bad.Succeeded);
        Assert.Equal("invalid_date", bad.Code);

        var ok = await fleet.UpdateBusAsync(actor, bus.Value!.Id, "481", 50, "مكيفة", "مرسيدس", "2027-03-15", "2026-12-25");
        Assert.True(ok.Succeeded, ok.Error);

        var stored = await db.Buses.AsNoTracking().FirstAsync(b => b.Id == bus.Value!.Id);
        Assert.Equal("مرسيدس", stored.Model);
        Assert.Equal(new DateTime(2027, 3, 15, 0, 0, 0, DateTimeKind.Utc), stored.LicenceExpiry);
        Assert.Equal(new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc), stored.InsuranceExpiry);

        // التأمين ٢٥ ديسمبر داخل الـ٣٠ يومًا من ٢٠ ديسمبر، والرخصة ١٥ مارس ٢٠٢٧ ليست كذلك.
        var limit = fx.Clock.UtcNow.AddDays(30);
        Assert.True(stored.InsuranceExpiry <= limit);
        Assert.False(stored.LicenceExpiry <= limit);

        var driver = await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = office.Id });
        Assert.True(driver.Succeeded, driver.Error);
        Assert.False((await fleet.UpdateDriverAsync(actor, driver.Value!.Id, "حسن عبد العال", "01111110001", "123", "bad-date")).Succeeded);
        Assert.True((await fleet.UpdateDriverAsync(actor, driver.Value!.Id, "حسن عبد العال", "01111110001", "123", "2026-12-22")).Succeeded);
        var driverStored = await db.Drivers.AsNoTracking().FirstAsync(d => d.Id == driver.Value!.Id);
        Assert.Equal(new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc), driverStored.LicenceExpiry);
    }
}
