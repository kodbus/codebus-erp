using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٥ — إعدادات التراخيص: الأنواع المتابَعة ومدة التنبيه،
/// وجدول «تراخيص تنتهي قريبًا» يحترم النوع والمدة معًا.
/// </summary>
public class LicenceSettingsTests
{
    [Fact(DisplayName = "إعدادات التراخيص: الأنواع ومدة التنبيه تحكم جدول التراخيص المنتهية قريبًا")]
    public async Task Licence_Settings_Control_Expiring_List()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LS", Name = "مكتب التراخيص", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerLS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerLS", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var settings = new SettingsService(db);
        var svc = new LicenceSettingsService(db, settings, fx.Clock);

        // الافتراضي قبل الحفظ: ثلاثة أنواع و٣٠ يومًا
        var def = await svc.GetAsync();
        Assert.Equal(3, def.Types.Count);
        Assert.Equal(30, def.AlertDays);

        var saved = await svc.SetAsync(actor, "رخصة حافلة، خط سير", 15);
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal(2, saved.Value!.Types.Count);
        Assert.Equal(15, saved.Value.AlertDays);

        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "LS-1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var today = Fmt.ToCairo(fx.Clock.UtcNow).Date;
        async Task AddDoc(string kind, int days)
        {
            var r = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest
            {
                OwnerType = "bus", OwnerId = bus.Id, Kind = kind, Number = "N-" + kind,
                ExpiresAt = today.AddDays(days).ToString("yyyy-MM-dd")
            });
            Assert.True(r.Succeeded, r.Error);
        }
        await AddDoc("رخصة حافلة", 10);   // داخل المدة ومن نوع متابَع
        await AddDoc("رخصة حافلة", 60);   // خارج المدة
        await AddDoc("فحص فني", 5);       // نوع غير متابَع

        var expiring = await svc.ExpiringAsync(actor);
        var row = Assert.Single(expiring);
        Assert.Equal("رخصة حافلة", row.Kind);
        Assert.Equal(today.AddDays(10), row.ExpiresAt!.Value.Date);

        // رفع المدة إلى ٩٠ يومًا يُدخل الرخصة البعيدة
        Assert.True((await svc.SetAsync(actor, "رخصة حافلة، خط سير", 90)).Succeeded);
        var wider = await svc.ExpiringAsync(actor);
        Assert.Equal(2, wider.Count);
    }
}
