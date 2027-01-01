using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الفكرة ٢ (أمر المالك ٢٧ ديسمبر): تنبيه فوري للمالك عند الحركة الحساسة — خصم كبير · تعديل أجرة ·
/// إلغاء تذكرة · فتح خزنة. القناة داخل البرنامج (جرس) بعتبات من الإعدادات. مقفول هنا.
/// </summary>
public class AlertsTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, AlertService alerts, SettingsService settings, Actor owner, Office office)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OA1", Name = "مكتب التنبيهات", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerA", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var settings = new SettingsService(db);
        await settings.EnsureTableAsync();
        var alerts = new AlertService(db, fx.Clock, settings);
        return (fx, db, alerts, settings, new Actor(user.Id, "ownerA", Role.Owner, "اختبار", office.Id), office);
    }

    [Fact(DisplayName = "التنبيه يُسجَّل ويُعدّ غير مقروء، و«تعليم الكل مقروءًا» يصفّره")]
    public async Task Raise_Then_MarkAllRead()
    {
        var (fx, db, alerts, settings, owner, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        await alerts.RaiseAsync("fare", "تعديل أجرة", "من ١٠٠ إلى ٢٠٠", owner, "Shipment", "SHP-1");
        await alerts.RaiseAsync("cancel", "إلغاء تذكرة", "السبب: خطأ", owner, "Ticket", "1");
        Assert.Equal(2, await alerts.UnreadCountAsync());

        var recent = await alerts.RecentAsync(10);
        Assert.Equal(2, recent.Count);
        Assert.Equal("cancel", recent[0].Kind);   // الأحدث أولًا
        Assert.Equal("ownerA", recent[0].ActorName);

        await alerts.MarkAllReadAsync();
        Assert.Equal(0, await alerts.UnreadCountAsync());
    }

    [Fact(DisplayName = "عتبة الخصم: ٢٠٪ افتراضيًا، وتُحفظ من الإعدادات وتُقرأ بعدها")]
    public async Task Discount_Threshold_Default_And_Update()
    {
        var (fx, db, alerts, settings, owner, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        Assert.Equal(20m, await alerts.DiscountThresholdAsync());
        await alerts.SetDiscountThresholdAsync(35m);
        Assert.Equal(35m, await alerts.DiscountThresholdAsync());
        Assert.Equal("35", await settings.GetAsync(AlertService.DiscountPercentKey, ""));
    }

    [Fact(DisplayName = "حساب نسبة الخصم صحيح، والخصم الصفري لا يُنبّه")]
    public void Discount_Percent_Math()
    {
        Assert.Equal(25m, AlertService.DiscountPercent(200m, 50m));
        Assert.Equal(0m, AlertService.DiscountPercent(200m, 0m));
        Assert.Equal(0m, AlertService.DiscountPercent(0m, 10m));
    }

    [Fact(DisplayName = "تعديل أجرة بوليصة يُنشئ تنبيه «تعديل أجرة» بنفسه في القاعدة")]
    public async Task Shipment_Fare_Edit_Raises_Alert()
    {
        var (fx, db, alerts, settings, owner, office) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var audit = new AuditService(db, fx.Clock);
        var svc = new ShipmentService(db, fx.Clock, audit, alerts);
        var added = await svc.AddAsync(owner, "مرسل", "01000000001", "مستلم", "01000000002", 1, 100m, true, null, null, null);
        Assert.True(added.Succeeded, added.Error);

        var upd = await svc.UpdateAsync(owner, added.Value!.Id, senderName: null, senderPhone: null,
            receiverName: null, receiverPhone: null, fromStationId: null, toStationId: null,
            pieces: null, amount: 175m, paid: null, note: null);
        Assert.True(upd.Succeeded, upd.Error);

        var alert = await db.OwnerAlerts.AsNoTracking().OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        Assert.NotNull(alert);
        Assert.Equal("fare", alert!.Kind);
        Assert.Contains("175", alert.Detail);
        Assert.Equal(1, await alerts.UnreadCountAsync());
    }
}
