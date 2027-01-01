using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الوردية: فتح بفكة، إقفال بمبلغ مُسلَّم، ورفض فرق نقدي بلا سبب.</summary>
public class ShiftTests
{
    [Fact(DisplayName = "الوردية: تُفتح مرة واحدة، ويُحسب المتوقع والفرق، ولا تُقفل بفرق بلا سبب")]
    public async Task Shift_OpenClose_ComputesDifference()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var treasury = new TreasuryService(db, fx.Clock, audit);
        var shifts = new ShiftService(db, treasury, audit, fx.Clock);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        Assert.True((await shifts.OpenAsync(office.Id, 100m, actor)).Succeeded);
        Assert.False((await shifts.OpenAsync(office.Id, 50m, actor)).Succeeded);   // وردية مفتوحة بالفعل

        // بيع 370 داخل الوردية
        Assert.True((await treasury.AddManualEntryAsync(actor, LedgerDirection.In, 370m, "تحصيل تذكرة", "تذكرة", office.Id)).Succeeded);

        var needReason = await shifts.CloseAsync(office.Id, 460m, null, null, null, actor);    // متوقع 470، فرق -10
        Assert.False(needReason.Succeeded);

        var closed = await shifts.CloseAsync(office.Id, 460m, "عجز 10 جنيه", null, null, actor);
        Assert.True(closed.Succeeded, closed.Error);
        Assert.Equal(-10m, closed.Value);
        Assert.Null(await shifts.CurrentAsync(office.Id));

        Assert.False((await shifts.CloseAsync(office.Id, 10m, null, null, null, actor)).Succeeded);  // لا وردية مفتوحة
    }
}
