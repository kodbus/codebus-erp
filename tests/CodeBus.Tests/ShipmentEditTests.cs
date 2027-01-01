using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: زر «تعديل» للبوليصة — كل الحقول تُعدَّل، كل تعديل يُسجَّل بالحقول التي تغيّرت،
/// وتغيّر الأجرة يُقيَّد في الخزينة **بالفرق وحده** لا بالمبلغ كله. المبطلَة لا تُعدَّل، والمحاسب لا يعدّل.
/// </summary>
public class ShipmentEditTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, ShipmentService svc, TreasuryService treasury, Actor clerk, int officeId)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF9", Name = "مكتب التعديل", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "clerk9", FullName = "موظف حجز", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new ShipmentService(db, fx.Clock, audit), new TreasuryService(db, fx.Clock, audit),
            new Actor(user.Id, "clerk9", Role.BookingClerk, "اختبار", office.Id), office.Id);
    }

    [Fact(DisplayName = "تعديل البوليصة: المستلم والأجرة يتغيّران، والتغيير مسجَّل بالحقول، والخزينة تُقيَّد بالفرق وحده")]
    public async Task Edit_Updates_Logs_And_Posts_Only_The_Difference()
    {
        var (fx, db, svc, treasury, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var before = await treasury.BalanceAsync(officeId);
        var added = await svc.AddAsync(clerk, "حمدي احمد", "01098558440", "محمود احمد", "01092424624", 2, 150m, true, null, null, null);
        Assert.True(added.Succeeded, added.Error);
        Assert.Equal(150m, await treasury.BalanceAsync(officeId) - before);

        var edited = await svc.UpdateAsync(clerk, added.Value!.Id,
            senderName: null, senderPhone: null,
            receiverName: "كريم حمدي", receiverPhone: "01022422986",
            fromStationId: null, toStationId: null, pieces: 3, amount: 400m, paid: true, note: "تعديل المستلم والأجرة");
        Assert.True(edited.Succeeded, edited.Error);

        // ١) البوليصة تحمل القيم الجديدة
        var row = await db.Shipments.AsNoTracking().FirstAsync(s => s.Id == added.Value!.Id);
        Assert.Equal("كريم حمدي", row.ReceiverName);
        Assert.Equal("01022422986", row.ReceiverPhone);
        Assert.Equal(3, row.Pieces);
        Assert.Equal(400m, row.Amount);
        Assert.Equal("حمدي احمد", row.SenderName);   // لم يُمسّ

        // ٢) سجل التغيير: الحقول التي تغيّرت فقط، بالفاعل
        var log = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Shipment" && a.EntityId == row.Code && a.Action == "تعديل بوليصة شحن")
            .OrderByDescending(a => a.Id).FirstAsync();
        Assert.Contains("المستلم", log.Details);
        Assert.Contains("هاتف المستلم", log.Details);
        Assert.Contains("القطع", log.Details);
        Assert.Contains("الأجرة", log.Details);
        Assert.DoesNotContain("المرسل:", log.Details);
        Assert.Equal(clerk.UserId, log.UserId);

        // ٣) الخزينة: قيد الفرق وحده ٢٥٠ (= ٤٠٠ − ١٥٠)، لا ٤٠٠ مزدوجة
        Assert.Equal(400m, await treasury.BalanceAsync(officeId) - before);
        var refs = await db.TreasuryTransactions.AsNoTracking().Where(t => t.ReferenceNumber == row.Code).ToListAsync();
        Assert.Equal(2, refs.Count);                       // الأصلي + فرق التعديل
        Assert.Contains(refs, t => t.Amount == 250m && t.Direction == LedgerDirection.In);

        // ٤) تعديل بلا تغيير يُرفض بوضوح
        var noChange = await svc.UpdateAsync(clerk, row.Id, "حمدي احمد", null, "كريم حمدي", null, null, null, 3, 400m, true, "تعديل المستلم والأجرة");
        Assert.False(noChange.Succeeded);
    }

    [Fact(DisplayName = "الإلغاء والدفع: تخفيض الأجرة يُقيَّد خروجًا بالفرق، والإلغاء مدفوعة→غير مدفوعة يردّ المبلغ كله، والمبطلَة لا تُعدَّل")]
    public async Task Edit_Reverses_On_Decrease_And_Blocks_Voided()
    {
        var (fx, db, svc, treasury, clerk, officeId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var before = await treasury.BalanceAsync(officeId);
        var added = await svc.AddAsync(clerk, "حمدي احمد", null, "محمود احمد", null, 1, 300m, true, null, null, null);
        Assert.True(added.Succeeded, added.Error);

        // تخفيض الأجرة ٣٠٠ ← ١٠٠: خروج ٢٠٠
        Assert.True((await svc.UpdateAsync(clerk, added.Value!.Id, null, null, null, null, null, null, null, 100m, null, null)).Succeeded);
        Assert.Equal(100m, await treasury.BalanceAsync(officeId) - before);

        // إلغاء الدفع: خروج ١٠٠ أخرى فيعود الأثر صفرًا
        Assert.True((await svc.UpdateAsync(clerk, added.Value!.Id, null, null, null, null, null, null, null, null, false, null)).Succeeded);
        Assert.Equal(before, await treasury.BalanceAsync(officeId));

        // المبطلَة لا تُعدَّل
        Assert.True((await svc.VoidAsync(clerk, added.Value!.Id, "فحص")).Succeeded);
        var blocked = await svc.UpdateAsync(clerk, added.Value!.Id, null, null, "اسم جديد", null, null, null, null, 50m, null, null);
        Assert.False(blocked.Succeeded);
        Assert.Equal("voided", blocked.Code);

        // المحاسب لا يعدّل
        var accountant = new Actor(clerk.UserId, "acc", Role.Accountant, "اختبار", officeId);
        var denied = await svc.UpdateAsync(accountant, added.Value!.Id, null, null, "اسم", null, null, null, null, 10m, null, null);
        Assert.False(denied.Succeeded);
    }
}
