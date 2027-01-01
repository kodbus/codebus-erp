using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٧٩ — نقاط استلام وتسليم الشحن في المدن: تُضاف وتُعدَّل وتُعطَّل،
/// ولا يراها مكتب آخر، والتعطيل لا يحذفها (الشحنات القديمة تحمل اسمها).
/// </summary>
public class ShippingPointTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, ShippingPointService points, Actor owner, Actor clerk2, int officeId, int office2Id, int stationId)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var o1 = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب أسيوط", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk2 = new AppUser { UserName = "cl2", FullName = "موظف أسيوط", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = o2.Id };
        db.Users.AddRange(owner, clerk2); await db.SaveChangesAsync();
        var st = new Station { Name = "طهطا", Governorate = "سوهاج", OfficeId = o1.Id, IsActive = true };
        db.Stations.Add(st); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new ShippingPointService(db, fx.Clock, audit),
            new Actor(owner.Id, "own", Role.Owner, "اختبار", o1.Id),
            new Actor(clerk2.Id, "cl2", Role.BookingClerk, "اختبار", o2.Id), o1.Id, o2.Id, st.Id);
    }

    [Fact(DisplayName = "البند ٧٩: نقطة شحن تُضاف باسمها وعنوانها وتليفونها ومواعيدها، وتُعدَّل، وتُعطَّل بلا حذف")]
    public async Task Point_Add_Edit_Deactivate()
    {
        var (fx, db, points, owner, _, officeId, _, stationId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        Assert.Equal(officeId, owner.OfficeId ?? -1);
        var add = await points.SaveAsync(owner, null, "نقطة طهطا — كشك عم صابر", stationId, "شارع الجمهورية أمام الموقف", "01001234567", "٩ ص إلى ٩ م، الجمعة مغلق", "صابر");
        Assert.True(add.Succeeded, add.Error);
        var p = add.Value!;
        Assert.Equal("01001234567", p.Phone);
        Assert.True(p.IsActive);
        Assert.Equal(officeId, p.OfficeId);

        var edit = await points.SaveAsync(owner, p.Id, "نقطة طهطا — كشك عم صابر (الفرع الثاني)", stationId, "شارع الجيش", "01001234568", "١٠ ص إلى ١٠ م", "صابر");
        Assert.True(edit.Succeeded, edit.Error);
        Assert.Equal("01001234568", (await db.ShippingPoints.AsNoTracking().FirstAsync(x => x.Id == p.Id)).Phone);

        Assert.True((await points.SetActiveAsync(owner, p.Id, false)).Succeeded);
        Assert.Empty(await points.ListAsync(owner, stationId));                      // المعطَّلة لا تظهر
        Assert.Single(await points.ListAsync(owner, stationId, includeInactive: true));
        Assert.Single(await db.ShippingPoints.AsNoTracking().ToListAsync());          // ولم تُحذف
    }

    [Fact(DisplayName = "البند ٧٩: نقطة مكتب آخر لا تظهر لموظف مكتب ثانٍ، ولا تُعدَّل بيده، والاسم الناقص يُرفض")]
    public async Task Point_Scoped_To_Office()
    {
        var (fx, db, points, owner, clerk2, officeId, _, stationId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var add = await points.SaveAsync(owner, null, "نقطة أسيوط — محل الأمانة", stationId, null, "01009998888", null, null);
        Assert.True(add.Succeeded, add.Error);

        // موظف مكتب آخر (أسيوط) لا يرى نقطة مكتب طهطا.
        var other = await points.SaveAsync(owner, null, "نقطة طهطا الثانية", stationId, null, null, null, null);
        Assert.True(other.Succeeded, other.Error);
        var visibleToClerk2 = await points.ListAsync(clerk2, null, includeInactive: true);
        Assert.DoesNotContain(visibleToClerk2, x => x.Id == other.Value!.Id);

        // ولا يعدّلها.
        var editByClerk = await points.SaveAsync(clerk2, other.Value!.Id, "محاولة تعديل", stationId, null, null, null, null);
        Assert.False(editByClerk.Succeeded);

        var bad = await points.SaveAsync(owner, null, "نق", stationId, null, null, null, null);
        Assert.False(bad.Succeeded);
        Assert.Equal("invalid_name", bad.Code);
    }
}
