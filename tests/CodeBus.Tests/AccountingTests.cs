using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>المحاسبة: لا قيد غير متوازن، والقفل يمنع أي حركة مالية في الفترة المقفولة.</summary>
public class AccountingTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Office Office, AppUser Owner, Actor Actor)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        return (fx, db, office, owner, new Actor(owner.Id, "owner", Role.Owner, "اختبار"));
    }

    [Fact(DisplayName = "المحاسبة: القيد المتوازن يُقبل، وغير المتوازن يُرفض، وميزان المراجعة يتساوى طرفاه")]
    public async Task Journal_RequiresBalance()
    {
        var (fx, db, office, owner, actor) = await SetupAsync();
        await using var _ = fx;
        await using var __ = db;

        var settings = new SettingsService(db);
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, settings);

        var unbalanced = await accounting.AddEntryAsync(actor, "2026-12-20", "قيد خطأ",
            new List<(string, decimal, decimal, string?)> { ("1010", 100m, 0m, "نقدية"), ("4010", 0m, 90m, "إيراد") });
        Assert.False(unbalanced.Succeeded);

        var single = await accounting.AddEntryAsync(actor, "2026-12-20", "سطر واحد",
            new List<(string, decimal, decimal, string?)> { ("1010", 100m, 0m, "نقدية") });
        Assert.False(single.Succeeded);

        var ok = await accounting.AddEntryAsync(actor, "2026-12-20", "تحصيل تذاكر",
            new List<(string, decimal, decimal, string?)> { ("1010", 370m, 0m, "نقدية"), ("4010", 0m, 370m, "إيراد") },
            office.Id);
        Assert.True(ok.Succeeded, ok.Error);

        var tb = await accounting.TrialBalanceAsync();
        Assert.True(tb.Balanced);
        Assert.Equal(370m, tb.Rows.Single(r => r.Code == "1010").Balance);
        Assert.Equal(-370m, tb.Rows.Single(r => r.Code == "4010").Balance);
    }

    [Fact(DisplayName = "قفل الحسابات: يمنع حركة الخزينة والتحصيل والقيد في الفترة المقفولة، ويُفتح بأمر المالك")]
    public async Task Lock_BlocksBackdatedMoney()
    {
        var (fx, db, office, owner, actor) = await SetupAsync();
        await using var _ = fx;
        await using var __ = db;

        var settings = new SettingsService(db);
        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, settings);
        var treasury = new TreasuryService(db, fx.Clock, audit, accounting);
        var collections = new CollectionService(db, fx.Clock, audit, accounting);

        var today = Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd");

        // قبل القفل: الحركة تُقبل
        Assert.True((await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 50m, "تحصيل", "قبل القفل", office.Id)).Succeeded);

        Assert.True((await accounting.SetLockAsync(actor, today)).Succeeded);

        // بعد القفل: أي حركة الآن مرفوضة لأن تاريخها داخل الفترة المقفولة
        var blocked = await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 10m, "تحصيل", "بعد القفل", office.Id);
        Assert.False(blocked.Succeeded);
        Assert.Equal("period_locked", blocked.Code);

        var emp = await collections.AddEmployeeAsync(actor, "موظف اختبار", "موظف حجز", office.Id, 0m, null, null);
        Assert.True(emp.Succeeded, emp.Error);
        Assert.False((await collections.CollectAsync(actor, emp.Value!.Id, 20m, "نقدي", null)).Succeeded);

        Assert.False((await accounting.AddEntryAsync(actor, today, "قيد بعد القفل",
            new List<(string, decimal, decimal, string?)> { ("1010", 5m, 0m, "نقدية"), ("4010", 0m, 5m, "إيراد") })).Succeeded);

        // فتح الحسابات يعيد العمل
        Assert.True((await accounting.SetLockAsync(actor, null)).Succeeded);
        Assert.True((await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 10m, "تحصيل", "بعد الفتح", office.Id)).Succeeded);
    }
}
