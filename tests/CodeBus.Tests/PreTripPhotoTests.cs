using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل «فحص السائق بالصور والتوقيع» (أمر المالك ٢٨ ديسمبر):
/// خمسة بنود مصوّرة أمام العشرة القائمة، ولا اكتمال بلا صورة لكل بند مصوَّر وبلا توقيع،
/// والبند الحرج (فرامل/إطارات) إن لم يجتز رُفع تنبيه عاجل للمالك والمدير باسم الواقعة.
/// </summary>
public class PreTripPhotoTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Trip Trip, Bus Bus)> Setup()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PT", Name = "مكتب الفحص", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPT", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "PT-700", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var trip = new Trip
        {
            OfficeId = office.Id, LineName = "سوهاج - أسيوط", OriginCity = "سوهاج", DestinationCity = "أسيوط",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(1), SeatCapacity = 40, TicketPrice = 50m,
            BusId = bus.Id, Status = TripStatus.Scheduled, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return (fx, db, actor, trip, bus);
    }

    [Fact(DisplayName = "خمسة بنود مصوّرة أمام العشرة القائمة، والحرج هو الفرامل والإطارات")]
    public void Photo_Catalog_Comes_First_And_Keeps_The_Ten()
    {
        Assert.Equal(15, PreTripCheckService.All.Count);
        Assert.Equal(new[] { "p_tires", "p_lights", "p_water", "p_brakes", "p_oil" },
            PreTripCheckService.All.Take(5).Select(x => x.Key).ToArray());
        Assert.All(PreTripCheckService.All.Take(5), x => Assert.True(PreTripCheckService.IsPhotoKey(x.Key)));
        Assert.All(PreTripCheckService.All.Skip(5), x => Assert.False(PreTripCheckService.IsPhotoKey(x.Key)));
        // العشرة القديمة كلها باقية بأسمائها
        foreach (var old in PreTripCheckService.Catalog)
            Assert.Contains(old.Key, PreTripCheckService.All.Select(x => x.Key));
        // قرار المالك ٢٨ ديسمبر: الحرجة ثلاثة — الفرامل والإطارات والزيت. هذا القفل يمنع رجوع الزيت إلى غير حرج.
        Assert.True(PreTripCheckService.IsCritical("p_brakes"));
        Assert.True(PreTripCheckService.IsCritical("p_tires"));
        Assert.True(PreTripCheckService.IsCritical("p_oil"));
        Assert.Equal(new[] { "p_brakes", "p_oil", "p_tires" }, PreTripCheckService.CriticalKeys.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(3, PreTripCheckService.CriticalKeys.Length);
        Assert.False(PreTripCheckService.IsCritical("p_lights"));
        Assert.False(PreTripCheckService.IsCritical("p_water"));
        Assert.False(PreTripCheckService.IsCritical("clean"));
    }

    [Fact(DisplayName = "كل البنود سليمة لكن بلا صور وبلا توقيع ⇒ الفحص يبقى ناقصًا ولا يُعلَّم مكتملًا")]
    public async Task Complete_Without_Photos_And_Signature_Stays_Draft()
    {
        var (fx, db, actor, trip, bus) = await Setup();
        await using var _fx = fx; await using var _db = db;
        var svc = new PreTripCheckService(db, fx.Clock, new AuditService(db, fx.Clock));
        var items = PreTripCheckService.All.Select(x => new PreTripCheckService.ItemInput(x.Key, "ok", null));
        var r1 = await svc.SaveAsync(actor, trip.Id, bus.Id, "سائق الفحص", null, items, null, null, default);
        Assert.True(r1.Ok);
        var check = await db.PreTripChecks.OrderByDescending(c => c.Id).FirstAsync();
        Assert.Equal("draft", check.Status);
        Assert.Null(check.CompletedAtUtc);
        Assert.Contains("صورة", r1.Message);

        // الصور موجودة والتوقيع ناقص ⇒ يبقى ناقصًا
        var photos = PreTripCheckService.PhotoCatalog.ToDictionary(c => c.Key, c => "pretrip/" + c.Key + ".jpg");
        var r2 = await svc.SaveAsync(actor, trip.Id, bus.Id, "سائق الفحص", null, items, photos, null, default);
        check = await db.PreTripChecks.OrderByDescending(c => c.Id).FirstAsync();
        Assert.Equal("draft", check.Status);
        Assert.Contains("توقيع", r2.Message);

        // الصور والتوقيع معًا ⇒ مكتمل
        var r3 = await svc.SaveAsync(actor, trip.Id, bus.Id, "سائق الفحص", null, items, photos, "pretrip/sign.png", default);
        check = await db.PreTripChecks.OrderByDescending(c => c.Id).FirstAsync();
        Assert.Equal("complete", check.Status);
        Assert.NotNull(check.CompletedAtUtc);
        Assert.NotNull(check.SignedAtUtc);
        Assert.Contains("مكتمل", r3.Message);
    }

    [Theory(DisplayName = "كل بند حرج من الثلاثة إن لم يجتز ⇒ تنبيه عاجل (فرامل · إطارات · زيت)")]
    [InlineData("p_brakes", "الفرامل")]
    [InlineData("p_tires", "الإطارات")]
    [InlineData("p_oil", "الزيت")]
    public async Task Each_Critical_Item_Raises_Alert(string key, string label)
    {
        var (fx, db, actor, trip, bus) = await Setup();
        await using var _fx = fx; await using var _db = db;
        var svc = new PreTripCheckService(db, fx.Clock, new AuditService(db, fx.Clock));
        var items = PreTripCheckService.All.Select(x => new PreTripCheckService.ItemInput(
            x.Key, x.Key == key ? "fault" : "ok", x.Key == key ? "لم يجتز" : null));
        var photos = PreTripCheckService.PhotoCatalog.ToDictionary(c => c.Key, c => "pretrip/" + c.Key + ".jpg");
        var r = await svc.SaveAsync(actor, trip.Id, bus.Id, "سائق الفحص", null, items, photos, "pretrip/sign.png", default);
        Assert.True(r.Ok);
        Assert.True(r.AlertRaised);
        var alert = await db.OwnerNotifications.FirstOrDefaultAsync(n => n.Kind == "pretrip_critical");
        Assert.NotNull(alert);
        Assert.Contains(label, alert!.Title);
        Assert.Contains(bus.Number, alert.Title);
        Assert.Contains(trip.Code, alert.Detail);
        Assert.Equal("trip", alert.RefType);
    }

    [Fact(DisplayName = "بند حرج لم يجتز ⇒ تنبيه عاجل باسم البند والرحلة والحافلة، ومرجعه الرحلة")]
    public async Task Failed_Critical_Item_Raises_Critical_Alert()
    {
        var (fx, db, actor, trip, bus) = await Setup();
        await using var _fx = fx; await using var _db = db;
        var svc = new PreTripCheckService(db, fx.Clock, new AuditService(db, fx.Clock));
        var items = PreTripCheckService.All.Select(x => new PreTripCheckService.ItemInput(
            x.Key, x.Key == "p_brakes" ? "fault" : "ok", x.Key == "p_brakes" ? "الفرامل تصفر" : null));
        var photos = PreTripCheckService.PhotoCatalog.ToDictionary(c => c.Key, c => "pretrip/" + c.Key + ".jpg");
        var r = await svc.SaveAsync(actor, trip.Id, bus.Id, "سائق الفحص", null, items, photos, "pretrip/sign.png", default);
        Assert.True(r.Ok);
        Assert.True(r.AlertRaised);

        var alert = await db.OwnerNotifications.FirstOrDefaultAsync(n => n.Kind == "pretrip_critical");
        Assert.NotNull(alert);
        Assert.Contains("الفرامل", alert!.Title);
        Assert.Contains(bus.Number, alert.Title);
        Assert.Contains(trip.Code, alert.Detail);
        Assert.Equal("trip", alert.RefType);
        Assert.Equal(trip.Id, alert.RefId);
        Assert.Equal(NotificationService.Kinds.First(k => k.Key == "pretrip_critical").Severity, "critical");
    }
}
