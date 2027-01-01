using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل قائمة فحص الحافلة (أمر المالك ٢٨ ديسمبر):
/// البنود التسعة ثابتة بأسمائها ومددها، وسجل يُكتب من شاشة الصيانة («تم») يظهر في مصدر الأسطول نفسه،
/// وما يُبطل («حذف») يخرج من القائمة ويبقى موسومًا، وآخر تنفيذ يُقرأ من التذاكر وسجلات الأسطول معًا.
/// </summary>
public class MaintChecklistTests
{
    [Fact(DisplayName = "البنود التسعة الثابتة بأسمائها ومددها")]
    public void Nine_Fixed_Items_With_Durations()
    {
        var expected = new (string, int)[]
        {
            ("تغيير زيت", 90), ("تغيير فلاتر", 90), ("فحص فرامل", 30), ("فحص إطارات", 180),
            ("فحص مياه", 30), ("فحص تكييف", 90), ("فحص سير", 90), ("فحص إضاءة", 30), ("فحص موتور عام", 30)
        };
        Assert.Equal(expected, BusMaintenance.DefaultTypes);
        Assert.Equal(9, BusMaintenance.DefaultTypes.Length);
    }

    [Fact(DisplayName = "سجل «تم» يظهر في المصدر الواحد، ويُستبعد عند الإبطال، ويجتمع مع التذاكر")]
    public async Task Done_Record_Feeds_Single_Source_And_Void_Hides_It()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 11, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "MK", Name = "مكتب الفحص", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "734", PlateNumber = "GFH-734", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();

        // «تم» يكتب سجلًا بتاريخ اللحظة والقادم على مدة النوع (٣٠ يومًا لفحص المياه)
        var now = fx.Clock.UtcNow;
        var log = new BusMaintenance
        {
            BusId = bus.Id, OfficeId = office.Id, Date = now, Type = "فحص مياه",
            NextDate = now.AddDays(30), Note = "تم من قائمة الفحص", CreatedAtUtc = now, UserId = 1
        };
        db.BusMaintenances.Add(log);
        await db.SaveChangesAsync();
        Assert.Equal(now.AddDays(30), log.NextDate);

        // تذكرة مغلقة لنوع آخر — تُقرأ من نفس المصدر
        db.MaintenanceTickets.Add(new MaintenanceTicket
        {
            Number = "MT-TEST-1", BusId = bus.Id, OfficeId = office.Id, FaultType = "تغيير زيت",
            MaintType = "تغيير زيت", Status = MaintenanceTicketStatus.Closed,
            OpenedAtUtc = now.AddDays(-1), ClosedAtUtc = now.AddDays(-1).AddHours(2)
        });
        await db.SaveChangesAsync();

        var feed = new MaintenanceFeedService(db);
        var map = await feed.LastDoneByTypeAsync(new[] { bus.Id });
        Assert.True(map.ContainsKey("فحص مياه"));
        Assert.Equal(now, map["فحص مياه"]);
        Assert.True(map.ContainsKey("تغيير زيت"));
        var recent = await feed.RecentBusLogsAsync(new[] { bus.Id });
        Assert.Single(recent);
        Assert.Equal("فحص مياه", recent[0].Type);

        // «حذف» = إبطال موسوم: يخرج من القائمة ويبقى في الجدول باسم من أبطل
        log.VoidedAtUtc = now.AddMinutes(5);
        log.VoidedByUserId = 7;
        log.VoidReason = "سجل بالخطأ";
        await db.SaveChangesAsync();
        var recentAfter = await feed.RecentBusLogsAsync(new[] { bus.Id });
        Assert.Empty(recentAfter);
        var mapAfter = await feed.LastDoneByTypeAsync(new[] { bus.Id });
        Assert.False(mapAfter.ContainsKey("فحص مياه"));
        var kept = await db.BusMaintenances.AsNoTracking().FirstAsync(m => m.Id == log.Id);
        Assert.NotNull(kept.VoidedAtUtc);
        Assert.Equal("سجل بالخطأ", kept.VoidReason);
    }
}
