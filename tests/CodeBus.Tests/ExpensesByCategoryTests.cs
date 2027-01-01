using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>المصروفات حسب التصنيف والمكتب: خارجة فقط، بلا معكوسة، ونسب صحيحة.</summary>
public class ExpensesByCategoryTests
{
    [Fact(DisplayName = "المصروفات: تُجمع بالتصنيف مع النسبة، وبالمكتب مع أكبر تصنيف، والمعكوسة تُستثنى")]
    public async Task Expenses_ByCategoryAndOffice()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var o1 = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        var o2 = new Office { Code = "B", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var today = Fmt.ToCairo(DateTime.UtcNow).Date;

        db.TreasuryTransactions.AddRange(
            new TreasuryTransaction { OccurredAtUtc = Fmt.FromCairo(today.AddHours(10)), Direction = LedgerDirection.Out, Amount = 600m, Category = "وقود", OfficeId = o1.Id, UserId = owner.Id },
            new TreasuryTransaction { OccurredAtUtc = Fmt.FromCairo(today.AddHours(11)), Direction = LedgerDirection.Out, Amount = 200m, Category = "وقود", OfficeId = o1.Id, UserId = owner.Id },
            new TreasuryTransaction { OccurredAtUtc = Fmt.FromCairo(today.AddHours(12)), Direction = LedgerDirection.Out, Amount = 200m, Category = "صيانة", OfficeId = o2.Id, UserId = owner.Id },
            new TreasuryTransaction { OccurredAtUtc = Fmt.FromCairo(today.AddHours(13)), Direction = LedgerDirection.Out, Amount = 999m, Category = "صيانة", OfficeId = o1.Id, UserId = owner.Id, ReversedAtUtc = now },
            new TreasuryTransaction { OccurredAtUtc = Fmt.FromCairo(today.AddHours(14)), Direction = LedgerDirection.In, Amount = 500m, Category = "تحصيل", OfficeId = o1.Id, UserId = owner.Id });
        await db.SaveChangesAsync();

        var svc = new EntityReportService(db, new SettingsService(db));
        var (cats, offs, total) = await svc.ExpensesByCategoryAsync(today, today);

        Assert.Equal(1000m, total);
        var fuel = cats.Single(c => c.Category == "وقود");
        Assert.Equal(800m, fuel.Amount);
        Assert.Equal(2, fuel.Count);
        Assert.Equal(80, fuel.SharePercent);
        Assert.Equal(20, cats.Single(c => c.Category == "صيانة").SharePercent);

        var sohag = offs.Single(o => o.Office == "مكتب سوهاج");
        Assert.Equal(800m, sohag.Amount);
        Assert.Equal("وقود", sohag.TopCategory);
        Assert.Equal(200m, offs.Single(o => o.Office == "مكتب طهطا").Amount);
    }
}
