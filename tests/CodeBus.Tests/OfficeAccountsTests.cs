using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>شجرة الحسابات: عشرة لكل مكتب، بلا حذف، وبلا تكرار عند إعادة التشغيل، وللمالك فقط.</summary>
public class OfficeAccountsTests
{
    [Fact(DisplayName = "ينشئ عشرة حسابات للمكتب، ويكمل الناقص فقط، ويرفض غير المالك")]
    public async Task Provisions_ten_per_office_idempotently()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var seed = await Fixtures.SeedAsync(db, fx);
        var audit = new AuditService(db, fx.Clock);
        var svc = new OfficeAccountsService(db, audit, fx.Clock);
        var owner = new Actor(seed.OwnerId, "owner", Role.Owner, "اختبار");
        var clerk = new Actor(seed.ClerkId, "clerk", Role.BookingClerk, "اختبار");

        var denied = await svc.ProvisionAsync(new[] { seed.OfficeId }, clerk);
        Assert.False(denied.Succeeded);
        Assert.Equal("forbidden", denied.Code);

        var first = await svc.ProvisionAsync(new[] { seed.OfficeId }, owner);
        Assert.True(first.Succeeded);
        Assert.Equal(10, first.Value!.Created);

        var users = await db.Users.Where(u => u.OfficeId == seed.OfficeId && u.Role == Role.BookingClerk).ToListAsync();
        Assert.Contains(users, u => u.FullName.EndsWith("١"));
        Assert.Contains(users, u => u.FullName.EndsWith("١٠"));
        Assert.All(users.Where(u => u.UserName.StartsWith("OFF-01-")), u => Assert.Equal(Role.BookingClerk, u.Role));

        var second = await svc.ProvisionAsync(new[] { seed.OfficeId }, owner);
        Assert.True(second.Succeeded);
        Assert.Equal(0, second.Value!.Created);
        Assert.Equal(10, second.Value.Skipped);
    }
}
