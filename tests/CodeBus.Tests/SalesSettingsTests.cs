using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٣٤ — إعدادات البيع: إيقاف الخصم، والحد الأقصى له، وأن الافتراضي هو سلوك اليوم بلا تغيير.
/// </summary>
public class SalesSettingsTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, SettingsService Settings, SalesInvoiceService Invoices)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SS", Name = "مكتب إعدادات البيع", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerSS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerSS", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        var invoices = new SalesInvoiceService(db, fx.Clock, audit, settings);
        return (fx, db, actor, settings, invoices);
    }

    private static List<SalesInvoiceService.LineInput> Lines(decimal price, decimal discount) => new()
    {
        new() { Description = "رحلة مدرسية", Quantity = 1, UnitPrice = price, Discount = discount }
    };

    [Fact(DisplayName = "الافتراضي: الخصم مسموح وبلا حد — لا يتغير شيء")]
    public async Task Default_Allows_Any_Discount()
    {
        var (fx, db, actor, _, invoices) = await Setup();
        await using var _fx = fx; await using var _db = db;
        var r = await invoices.CreateAsync(actor, actor.OfficeId!.Value, "عميل افتراضي", null, null, Lines(1000m, 300m), 14m, null, null, null);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(700m, r.Value!.SubTotal);
    }

    [Fact(DisplayName = "إيقاف الخصم من الإعدادات يرفض أي فاتورة فيها خصم")]
    public async Task Disabled_Discount_Is_Rejected()
    {
        var (fx, db, actor, settings, invoices) = await Setup();
        await using var _fx = fx; await using var _db = db;
        await settings.SetAsync(SettingsService.SalesDiscountAllowed, "0");
        var r = await invoices.CreateAsync(actor, actor.OfficeId!.Value, "عميل خصم", null, null, Lines(1000m, 50m), 14m, null, null, null);
        Assert.False(r.Succeeded);
        Assert.Equal("discount_not_allowed", r.Code);

        // بلا خصم تمر الفاتورة
        var ok = await invoices.CreateAsync(actor, actor.OfficeId!.Value, "عميل بلا خصم", null, null, Lines(1000m, 0m), 14m, null, null, null);
        Assert.True(ok.Succeeded, ok.Error);
    }

    [Fact(DisplayName = "الحد الأقصى للخصم: ٢٠٪ مرفوض و٥٪ مقبول عند حد ١٠٪")]
    public async Task Max_Discount_Cap_Is_Enforced()
    {
        var (fx, db, actor, settings, invoices) = await Setup();
        await using var _fx = fx; await using var _db = db;
        await settings.SetAsync(SettingsService.SalesMaxDiscountPercent, "10");
        var over = await invoices.CreateAsync(actor, actor.OfficeId!.Value, "عميل خصم كبير", null, null, Lines(1000m, 200m), 14m, null, null, null);
        Assert.False(over.Succeeded);
        Assert.Equal("discount_over_cap", over.Code);
        Assert.Contains("20", over.Error);

        var under = await invoices.CreateAsync(actor, actor.OfficeId!.Value, "عميل خصم صغير", null, null, Lines(1000m, 50m), 14m, null, null, null);
        Assert.True(under.Succeeded, under.Error);
    }
}
