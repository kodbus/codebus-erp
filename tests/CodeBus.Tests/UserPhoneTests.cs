using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٣٠ ديسمبر: خانة الهاتف في سجل المستخدم تُحفظ وحدها —
/// بلا تغيير دور ولا مكتب ولا كلمة مرور، وتشمل حساب المالك، والرقم غير الصالح يُرفض.
/// </summary>
public class UserPhoneTests
{
    [Fact(DisplayName = "هاتف المستخدم: يُحفظ وحده، والدور والمكتب وكلمة المرور لا تتغيّر، والرقم غير الصالح يُرفض")]
    public async Task Phone_Only_Update()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = Fixtures.MakeUser("owner", Role.Owner);
        var manager = Fixtures.MakeUser("mgr", Role.Manager, officeId: office.Id);
        db.Users.AddRange(owner, manager); await db.SaveChangesAsync();
        var auth = new AuthService(db, fx.Clock, new AuditService(db, fx.Clock));
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var mgrActor = new Actor(manager.Id, "mgr", Role.Manager, "اختبار", office.Id);

        var before = await db.Users.AsNoTracking().FirstAsync(u => u.Id == manager.Id);
        Assert.True((await auth.UpdateUserPhoneAsync(ownerActor, manager.Id, "01098558440")).Succeeded);
        var after = await db.Users.AsNoTracking().FirstAsync(u => u.Id == manager.Id);
        Assert.Equal("01098558440", after.Phone);
        Assert.Equal(before.Role, after.Role);                 // الدور كما هو
        Assert.Equal(before.OfficeId, after.OfficeId);         // المكتب كما هو
        Assert.Equal(before.PasswordHash, after.PasswordHash); // كلمة المرور كما هي

        // حساب المالك: الرقم يُحفظ، والدور يبقى مالكًا.
        Assert.True((await auth.UpdateUserPhoneAsync(ownerActor, owner.Id, "01092424624")).Succeeded);
        var ownerAfter = await db.Users.AsNoTracking().FirstAsync(u => u.Id == owner.Id);
        Assert.Equal("01092424624", ownerAfter.Phone);
        Assert.Equal(Role.Owner, ownerAfter.Role);

        // رقم غير صالح.
        var bad = await auth.UpdateUserPhoneAsync(ownerActor, manager.Id, "123");
        Assert.False(bad.Succeeded);
        Assert.Equal("invalid_phone", bad.Code);

        // مدير لا يملك صلاحية إدارة المستخدمين.
        var denied = await auth.UpdateUserPhoneAsync(mgrActor, manager.Id, "01000000000");
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);
    }
}
