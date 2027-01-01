using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٨٢ — إيراد الشحن في التقارير: سطر مستقل في كشف اليوم، يقرأ الشحنات نفسها
/// فيشمل غير المدفوع، ولا يخلط الشحن بإيراد التذاكر.
/// </summary>
public class ShipmentRevenueReportTests
{
    [Fact(DisplayName = "البند ٨٢: إيراد شحن اليوم = عدد الشحنات وأجورها والمحصَّل وغير المدفوع، والمبطل لا يُحسب")]
    public async Task Shipment_Revenue_In_Daily_Report()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "own", Role.Owner, "اختبار");
        var svc = new ShipmentService(db, fx.Clock, new AuditService(db, fx.Clock));

        Assert.True((await svc.AddAsync(actor, "حمدي احمد", null, "محمود احمد", null, 1, 100m, true, null, null, null)).Succeeded);
        Assert.True((await svc.AddAsync(actor, "كريم حمدي", null, "كيمو", null, 2, 50m, false, null, null, null)).Succeeded);
        // شحنة مبطلَة: لا تُحسب.
        var voided = await svc.AddAsync(actor, "سيد علي", null, "مستلم ملغي", null, 1, 70m, true, null, null, null);
        Assert.True(voided.Succeeded, voided.Error);
        Assert.True((await svc.VoidAsync(actor, voided.Value!.Id, "اختبار إبطال")).Succeeded);

        var reports = new ReportService(db);
        var day = Fmt.ToCairo(fx.Clock.UtcNow).Date;
        var r = await reports.ShipmentRevenueDayAsync(actor, null, day);
        Assert.Equal(2, r.Count);
        Assert.Equal(150m, r.Total);
        Assert.Equal(100m, r.Paid);
        Assert.Equal(50m, r.Unpaid);
        Assert.Equal(1, r.PaidCount);
        Assert.Equal(67m, r.PaidPercent);

        // يوم بلا شحنات.
        var empty = await reports.ShipmentRevenueDayAsync(actor, null, day.AddDays(-1));
        Assert.Equal(0, empty.Count);
        Assert.Equal(0m, empty.Total);
    }
}
