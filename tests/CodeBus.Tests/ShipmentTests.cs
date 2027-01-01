using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الشحنات: بيانات المرسل والمستلم مطلوبة، والشحنة المدفوعة تُدخل الخزينة بحركة واحدة.</summary>
public class ShipmentTests
{
    [Fact(DisplayName = "الشحنة: تُسجَّل، والمدفوعة تُدخل الخزينة، ويُرفض الناقص")]
    public async Task Shipments_RecordAndPay()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف حجز", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var shipments = new ShipmentService(db, fx.Clock, audit);
        var actor = new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);

        Assert.False((await shipments.AddAsync(actor, "حم", null, "مستلم", null, 1, 10m, true, null, null, null)).Succeeded);
        Assert.False((await shipments.AddAsync(actor, "حمدي احمد", null, "م", null, 1, 10m, true, null, null, null)).Succeeded);
        Assert.False((await shipments.AddAsync(actor, "حمدي احمد", null, "محمود احمد", null, 0, 10m, true, null, null, null)).Succeeded);

        var before = await treasury.BalanceAsync(office.Id);
        var added = await shipments.AddAsync(actor, "حمدي احمد", "01098558440", "محمود احمد", "01092424624", 2, 150m, true, null, null, "طرود");
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal(150m, await treasury.BalanceAsync(office.Id) - before);
        Assert.StartsWith("SHP-", added.Value!.Code);

        var unpaid = await shipments.AddAsync(actor, "كريم حمدي", "01022422986", "كيمو", null, 1, 90m, false, null, null, null);
        Assert.True(unpaid.Succeeded, unpaid.Error);
        Assert.Equal(150m, await treasury.BalanceAsync(office.Id) - before);   // غير المدفوعة لا تدخل الخزينة

        Assert.Equal(2, (await shipments.RecentAsync()).Count);
    }
}
