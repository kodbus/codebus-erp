using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>قطع الغيار: حركة الإدخال تزيد والإخراج ينقص، ولا إخراج أكبر من المتاح، وتُعرض محاولات الدخول الفاشلة وحدها.</summary>
public class PartsTests
{
    [Fact(DisplayName = "المخزن: إدخال وإخراج يحدّثان الكمية، ورفض الإخراج الزائد، وتصفية محاولات الدخول الفاشلة")]
    public async Task Parts_MovesUpdateQuantity()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var parts = new PartService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        Assert.False((await parts.AddAsync(actor, "ف", null, 0, 0m)).Succeeded);
        var added = await parts.AddAsync(actor, "فلتر زيت", "F-1", 10, 120m, 3);
        Assert.True(added.Succeeded, added.Error);
        Assert.False((await parts.AddAsync(actor, "فلتر زيت", null, 0, 0m)).Succeeded);

        var id = added.Value!.Id;
        Assert.True((await parts.MoveAsync(actor, id, 5, "in", "توريد")).Succeeded);
        Assert.Equal(15, (await parts.ListAsync()).Single().Quantity);

        Assert.True((await parts.MoveAsync(actor, id, 4, "out", "تركيب")).Succeeded);
        Assert.Equal(11, (await parts.ListAsync()).Single().Quantity);

        Assert.False((await parts.MoveAsync(actor, id, 99, "out", null)).Succeeded);
        Assert.False((await parts.MoveAsync(actor, id, 0, "in", null)).Succeeded);
        Assert.Equal(2, (await parts.MovesAsync()).Count);

        // محاولات الدخول الفاشلة وحدها
        db.AuditLogs.Add(new AuditLog { OccurredAtUtc = fx.Clock.UtcNow, UserName = "غير معروف", RoleName = "غير معروف", Action = "محاولة دخول فاشلة", EntityType = "User", Details = "اسم المستخدم المُدخل: test" });
        db.AuditLogs.Add(new AuditLog { OccurredAtUtc = fx.Clock.UtcNow, UserName = "owner", RoleName = "المالك", Action = "تسجيل دخول", EntityType = "User", Details = "دخول" });
        await db.SaveChangesAsync();

        var failed = await audit.FailedLoginsAsync();
        Assert.Single(failed);
        Assert.Contains("فاشلة", failed[0].Action);
    }
}
