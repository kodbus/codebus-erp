using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>التحويل بين الخزائن: حركتان متقابلتان، وتغيير الأرصدة، ورفض الحالات غير الصحيحة.</summary>
public class TransferTests
{
    [Fact(DisplayName = "التحويل بين الخزائن ينشئ حركتين ويغيّر الرصيدين، ويُرفض لنفس المكتب ولغير المصرح")]
    public async Task Transfer_MovesMoneyBetweenOffices()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var a = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        var b = new Office { Code = "B", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = now };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var treasury = new TreasuryService(db, fx.Clock, new AuditService(db, fx.Clock));
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        // رصيد افتتاحي 1000 في طهطا
        var seed = await treasury.AddManualEntryAsync(ownerActor, LedgerDirection.In, 1000m, "تحصيل", "رصيد افتتاحي", a.Id);
        Assert.True(seed.Succeeded, seed.Error);

        var result = await treasury.TransferAsync(ownerActor, a.Id, b.Id, 250m, "تحويل اختبار");
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(750m, await treasury.BalanceAsync(a.Id));
        Assert.Equal(250m, await treasury.BalanceAsync(b.Id));

        // المرجع واحد للحركتين، والحركتان متقابلتان
        var rows = await treasury.RecentAsync(10);
        var transferRows = rows.Where(r => r.Category == "تحويل بين الخزائن").ToList();
        Assert.Equal(2, transferRows.Count);
        Assert.Single(transferRows.Select(r => r.ReferenceNumber).Distinct());
        Assert.Contains(transferRows, r => r.Direction == LedgerDirection.Out && r.Amount == 250m);
        Assert.Contains(transferRows, r => r.Direction == LedgerDirection.In && r.Amount == 250m);

        var same = await treasury.TransferAsync(ownerActor, a.Id, a.Id, 10m, "خطأ");
        Assert.False(same.Succeeded);

        var negative = await treasury.TransferAsync(ownerActor, a.Id, b.Id, -5m, "سالب");
        Assert.False(negative.Succeeded);

        var zero = await treasury.TransferAsync(ownerActor, a.Id, b.Id, 0m, "صفر");
        Assert.False(zero.Succeeded);

        var clerk = new Actor(2, "tahta@codebus.app", Role.BookingClerk, "اختبار", a.Id);
        var forbidden = await treasury.TransferAsync(clerk, a.Id, b.Id, 10m, "غير مصرح");
        Assert.False(forbidden.Succeeded);
    }
}
