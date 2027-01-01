using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٤ — موازنة التراخيص: المبلغ المخطط لكل سنة مقابل المصروف الفعلي لفئة «تراخيص»،
/// مع المتبقي ونسبة الاستهلاك.
/// </summary>
public class LicenceBudgetTests
{
    [Fact(DisplayName = "موازنة التراخيص: مخطط مقابل فعلي ومتبقي ونسبة استهلاك")]
    public async Task Budget_Compares_Planned_With_Actual()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LB", Name = "مكتب الموازنة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerLB", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerLB", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var svc = new LicenceBudgetService(db, settings);

        var saved = await svc.SetAsync(actor, 2026, 10000m);
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal(10000m, saved.Value!.Planned);
        Assert.Equal(0m, saved.Value.Actual);

        var expenses = new ExpenseService(db, fx.Clock, audit);
        Assert.True((await expenses.AddAsync(actor, office.Id, "تراخيص", 4000m, "تجديد رخصة حافلة", null)).Succeeded);
        Assert.True((await expenses.AddAsync(actor, office.Id, "وقود", 900m, "سولار", null)).Succeeded);

        var after = await svc.GetAsync(actor, 2026);
        Assert.Equal(10000m, after.Planned);
        Assert.Equal(4000m, after.Actual);      // الوقود لا يُحسب داخل موازنة التراخيص
        Assert.Equal(6000m, after.Remaining);
        Assert.Equal(40, after.Percent);

        // سنة أخرى لا تتأثر
        var other = await svc.GetAsync(actor, 2027);
        Assert.Equal(0m, other.Planned);
        Assert.Equal(0m, other.Actual);
    }
}
