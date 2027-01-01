using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٥٥: تقويم العطلات — إضافة، منع التكرار، وإيقاف بلا حذف.</summary>
public class HolidayTests
{
    [Fact(DisplayName = "العطلات: تُضاف بتاريخها، ويُرفض تكرار اليوم، وتُوقف بلا حذف")]
    public async Task Holidays_Save_Duplicate_Toggle()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var hol = new HolidayService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var today = Fmt.ToCairo(now).Date;
        var d1 = today.AddDays(20).ToString("yyyy-MM-dd");

        var ok = await hol.SaveAsync(actor, 0, "عيد الفطر", d1, "رسمية", true, null);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.True(await hol.IsHolidayAsync(today.AddDays(20)));
        Assert.False(await hol.IsHolidayAsync(today.AddDays(21)));

        Assert.False((await hol.SaveAsync(actor, 0, "عطلة أخرى", d1, "شركة", false, null)).Succeeded);   // نفس اليوم
        Assert.False((await hol.SaveAsync(actor, 0, "بلا تاريخ", null, "رسمية", true, null)).Succeeded);
        Assert.False((await hol.SaveAsync(actor, 0, "x", d1, "رسمية", true, null)).Succeeded);            // اسم قصير

        var list = await hol.ListAsync(today.AddDays(20).Year, false);
        Assert.Single(list);
        Assert.Equal("عيد الفطر", list[0].Name);
        Assert.True(list[0].IsPaid);

        Assert.True((await hol.ToggleAsync(actor, ok.Value!.Id)).Succeeded);
        Assert.Empty(await hol.ListAsync(today.AddDays(20).Year, false));               // الموقوفة لا تظهر
        Assert.Single(await hol.ListAsync(today.AddDays(20).Year, true));               // وباقية في التقويم
        Assert.False(await hol.IsHolidayAsync(today.AddDays(20)));          // والموقوفة ليست عطلة
    }
}
