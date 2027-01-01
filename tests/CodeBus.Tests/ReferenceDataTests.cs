using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// «البيانات المرجعية والعدّادات» في الإعدادات (قرار المالك ٢٥ ديسمبر):
/// تحديث البيانات المرجعية لا يحذف شيئًا، وتصفير عدّاد «الجديد» يضبط خط أساس لكل مستخدم.
/// </summary>
public class ReferenceDataTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Actor Owner, ReferenceDataService Svc, SettingsService Settings);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var owner = new AppUser { UserName = "rdOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "rdOwner", Role.Owner, "اختبار");
        var settings = new SettingsService(db);
        return new Fx(fx, db, actor, new ReferenceDataService(db, settings, fx.Clock), settings);
    }

    [Fact(DisplayName = "تحديث البيانات المرجعية يضمن الدليل القياسي ولا يحذف حسابًا أضافه المالك")]
    public async Task Refresh_Keeps_Existing_Data()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        f.Ctx.Accounts.Add(new Account { Code = "9999", Name = "حساب المالك الخاص", Type = "exp", Nature = "dr", IsActive = true });
        await f.Ctx.SaveChangesAsync();

        var before = await f.Ctx.Accounts.CountAsync();
        var result = await f.Svc.RefreshAsync(f.Owner);
        var after = await f.Ctx.Accounts.CountAsync();

        Assert.True(after >= before);
        Assert.Equal(after, result.Accounts);
        Assert.Equal(after - before, result.Added);
        Assert.True(await f.Ctx.Accounts.AnyAsync(a => a.Code == "9999"));   // حساب المالك باقٍ
        Assert.True(await f.Ctx.Accounts.AnyAsync(a => a.Code == "1010"));   // والدليل القياسي موجود
    }

    [Fact(DisplayName = "تصفير عدّاد الجديد: خط الأساس يصير وقت التصفير، وما قبله لا يُعدّ جديدًا")]
    public async Task Reset_Audit_Counter_Sets_Baseline()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        Assert.Equal(DateTime.MinValue, await f.Svc.AuditBaselineAsync(f.Owner.UserId));

        await f.Svc.ResetAuditCounterAsync(f.Owner.UserId);
        var baseline = await f.Svc.AuditBaselineAsync(f.Owner.UserId);
        Assert.Equal(f.Db.Clock.UtcNow, baseline);
        Assert.True(baseline > DateTime.MinValue);
    }
}
