using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الفكرة ٤ (أمر المالك ٢٧ ديسمبر): قفل اليوم بعد التقفيل — لا تعديل على مستندات يوم مقفول
/// إلا بفتح مسجَّل باسم المالك، بمن ومتى ولماذا.
/// </summary>
public class DayLockTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, DayLockService svc, Actor owner, Actor clerk, Office office)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OD1", Name = "مكتب القفل", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var ownerUser = new AppUser { UserName = "ownD", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerkUser = new AppUser { UserName = "clkD", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(ownerUser, clerkUser);
        await db.SaveChangesAsync();
        return (fx, db, new DayLockService(db, fx.Clock),
            new Actor(ownerUser.Id, "ownD", Role.Owner, "اختبار", null),
            new Actor(clerkUser.Id, "clkD", Role.BookingClerk, "اختبار", office.Id), office);
    }

    [Fact(DisplayName = "القفل للمالك وحده، والفتح يحتاج سببًا مكتوبًا ويُسجَّل بمن ومتى")]
    public async Task Lock_And_Unlock_Rules()
    {
        var (fx, db, svc, owner, clerk, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var day = new DateTime(2026, 12, 27);

        Assert.False((await svc.LockAsync(clerk, day)).Succeeded);       // الموظف لا يقفل
        var locked = await svc.LockAsync(owner, day);
        Assert.True(locked.Succeeded, locked.Error);
        Assert.True(await svc.IsLockedAsync(new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc)));

        Assert.False((await svc.LockAsync(owner, day)).Succeeded);       // مقفول بالفعل

        Assert.False((await svc.UnlockAsync(owner, "2026-12-27", "  ")).Succeeded);   // بلا سبب
        Assert.False((await svc.UnlockAsync(clerk, "2026-12-27", "سبب كافٍ للفتح")).Succeeded); // الموظف لا يفتح

        var opened = await svc.UnlockAsync(owner, "2026-12-27", "تصحيح بوليصة مسجَّلة بالخطأ");
        Assert.True(opened.Succeeded, opened.Error);
        Assert.False(await svc.IsLockedAsync(new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc)));

        var row = await db.DayLocks.AsNoTracking().FirstAsync();
        Assert.Equal("ownD", row.LockedByName);
        Assert.Equal("ownD", row.UnlockedByName);
        Assert.Equal("تصحيح بوليصة مسجَّلة بالخطأ", row.UnlockReason);
        Assert.NotNull(row.UnlockedAtUtc);
    }

    [Fact(DisplayName = "يوم مقفول: تعديل البوليصة يُرفض برمز day_locked ولا يتغيّر المبلغ")]
    public async Task Locked_Day_Blocks_Shipment_Edit()
    {
        var (fx, db, svc, owner, clerk, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var audit = new AuditService(db, fx.Clock);
        var shipments = new ShipmentService(db, fx.Clock, audit, null, svc);
        var added = await shipments.AddAsync(owner, "مرسل", "01000000001", "مستلم", "01000000002", 1, 100m, true, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        var ship = await db.Shipments.AsNoTracking().FirstAsync(s => s.Id == added.Value!.Id);

        var day = Fmt.ToCairo(ship.AtUtc).Date;
        Assert.True((await svc.LockAsync(owner, day)).Succeeded);

        var upd = await shipments.UpdateAsync(owner, ship.Id, null, null, null, null, null, null, null, 175m, null, null);
        Assert.False(upd.Succeeded);
        Assert.Equal("day_locked", upd.Code);
        Assert.Equal(100m, (await db.Shipments.AsNoTracking().FirstAsync(s => s.Id == ship.Id)).Amount);

        // بعد الفتح المسجَّل يعمل التعديل
        Assert.True((await svc.UnlockAsync(owner, day.ToString("yyyy-MM-dd"), "تصحيح مسجَّل للاختبار")).Succeeded);
        var upd2 = await shipments.UpdateAsync(owner, ship.Id, null, null, null, null, null, null, null, 175m, null, null);
        Assert.True(upd2.Succeeded, upd2.Error);
        Assert.Equal(175m, (await db.Shipments.AsNoTracking().FirstAsync(s => s.Id == ship.Id)).Amount);
    }
}
