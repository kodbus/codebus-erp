using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>التحصيل من الموظفين: لا تحصيل بلا موظف، ولا بمبلغ غير موجب، وكل تحصيل يدخل الخزينة مرة واحدة بنفس المرجع.</summary>
public class CollectionTests
{
    [Fact(DisplayName = "التحصيل: يُسجَّل بحركة خزينة واحدة بنفس المبلغ والمرجع، ويظهر في إجمالي الموظف")]
    public async Task Collect_RecordsOneTreasuryMovement()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = now, OfficeId = office.Id };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var collections = new CollectionService(db, fx.Clock, audit);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var clerkActor = new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);

        var added = await collections.AddEmployeeAsync(ownerActor, "احمد محمد نوح", "موظف حجز", office.Id, 3500m, "01000000000", "4066");
        Assert.True(added.Succeeded, added.Error);
        var emp = added.Value!;

        // موظف حجز لا يحصّل
        Assert.False((await collections.CollectAsync(clerkActor, emp.Id, 100m, "نقدي", null)).Succeeded);
        // مبلغ صفر أو سالب مرفوض
        Assert.False((await collections.CollectAsync(ownerActor, emp.Id, 0m, "نقدي", null)).Succeeded);
        Assert.False((await collections.CollectAsync(ownerActor, emp.Id, -5m, "نقدي", null)).Succeeded);
        // موظف غير موجود مرفوض
        Assert.False((await collections.CollectAsync(ownerActor, 9999, 100m, "نقدي", null)).Succeeded);

        var before = await treasury.BalanceAsync(office.Id);
        var ok = await collections.CollectAsync(ownerActor, emp.Id, 370m, "نقدي", "تحصيل تذاكر");
        Assert.True(ok.Succeeded, ok.Error);
        var row = ok.Value!;

        Assert.Equal(370m, await treasury.BalanceAsync(office.Id) - before);
        var movements = await db.TreasuryTransactions.Where(t => t.ReferenceNumber == row.ReferenceNumber).ToListAsync();
        Assert.Single(movements);
        Assert.Equal(LedgerDirection.In, movements[0].Direction);
        Assert.Equal(370m, movements[0].Amount);
        Assert.Equal(movements[0].Id, row.TreasuryTransactionId);

        var summary = await collections.SummaryAsync(office.Id);
        var mine = summary.Single(s => s.EmployeeId == emp.Id);
        Assert.Equal(1, mine.Count);
        Assert.Equal(370m, mine.Total);

        // موظف مكرر بنفس الاسم في نفس المكتب مرفوض
        Assert.False((await collections.AddEmployeeAsync(ownerActor, "احمد محمد نوح", "موظف حجز", office.Id, 0m, null, null)).Succeeded);
        // غير المالك لا يضيف موظفين
        Assert.False((await collections.AddEmployeeAsync(clerkActor, "اسم آخر", "موظف حجز", office.Id, 0m, null, null)).Succeeded);
    }
}
