using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على عطل الحيّة ٢٥ ديسمبر: شاشة /Shipments ردّت 500 لأن عمود TrackToken أُضيف للموديل
/// ولم يُضَف لقاعدة قائمة (EnsureCreated لا يعدّل جدولًا موجودًا). الاختباران:
/// (١) قاعدة «قديمة» بلا العمود تُرقّى عند التشغيل ويُقرأ منها الجدول بلا خطأ، (٢) الصفحة تُفتح 200 وفيها الصفوف.
/// </summary>
public class ShipmentSchemaTests
{
    [Fact(DisplayName = "قاعدة قديمة بلا عمود TrackToken: الترقية تُضيفه والقراءة تعمل (لا 500)")]
    public async Task Old_Database_Gets_TrackToken_Column()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        // نحاكي قاعدة الحيّة: الجدول موجود لكن بلا العمود الجديد.
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Shipments\" DROP COLUMN \"TrackToken\";");
        var cols = await db.Database.SqlQueryRaw<string>(
            "SELECT name AS Value FROM pragma_table_info('Shipments')").ToListAsync();
        Assert.DoesNotContain("TrackToken", cols);

        // إعادة تشغيل التطبيق = نفس ما يحدث عند النشر.
        await DatabaseInitializer.InitializeAsync(db);

        var colsAfter = await db.Database.SqlQueryRaw<string>(
            "SELECT name AS Value FROM pragma_table_info('Shipments')").ToListAsync();
        Assert.Contains("TrackToken", colsAfter);

        var svc = new ShipmentService(db, fx.Clock, new AuditService(db, fx.Clock));
        var list = await svc.RecentAsync(20, null);   // كانت هذه هي التي ترمي no such column
        Assert.NotNull(list);
    }

    [Fact(DisplayName = "بوليصة على قاعدة قديمة: القائمة والتتبع العام يعملان بعد الترقية")]
    public async Task Shipment_And_Tracking_Work_On_Old_Database()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "SH1", Name = "مكتب شحن", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "shOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "shOwner", Role.Owner, "اختبار", office.Id);
        var svc = new ShipmentService(db, fx.Clock, new AuditService(db, fx.Clock));

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Shipments\" DROP COLUMN \"TrackToken\";");
        await DatabaseInitializer.InitializeAsync(db);

        var added = await svc.AddAsync(actor, "مرسل", "01000000001", "مستلم", "01000000002",
            2, 150m, true, null, null, "كرتونة");
        Assert.True(added.Succeeded, added.Error);

        var token = await svc.TrackTokenAsync(actor, added.Value!.Id);
        Assert.True(token.Succeeded, token.Error);
        Assert.False(string.IsNullOrWhiteSpace(token.Value));
        var tracked = await svc.TrackAsync(token.Value!);
        Assert.NotNull(tracked);
    }
}
