using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بند ٧ و٨: تنبيهات المالك والتقرير الليلي (داخل البرنامج فقط).</summary>
public class NotificationTests
{
    [Fact(DisplayName = "التنبيه يُخزَّن بشدّته ونوعه ويُعدّ غير مقروء ثم يُعلَّم مقروءًا")]
    public async Task Raise_List_MarkRead()
    {
        var f = new TestDb();
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var svc = new NotificationService(db, f.Clock);

        await svc.RaiseAsync("treasury_diff", "فرق في خزنة جهينة", "٧٤٠ ج أقل من المتوقع");
        await svc.RaiseAsync("cancel", "إلغاء تذكرة", "T-1 · الراكب");

        var rows = await svc.RecentAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("critical", rows.Single(r => r.Kind == "treasury_diff").Severity);
        Assert.Equal("warn", rows.Single(r => r.Kind == "cancel").Severity);
        Assert.Equal(2, await svc.UnreadCountAsync());

        await svc.MarkReadAsync(rows[0].Id);
        Assert.Equal(1, await svc.UnreadCountAsync());
    }

    [Fact(DisplayName = "الفلترة بالنوع تعمل، والاسم العربي للنوع صحيح")]
    public async Task Filter_By_Kind()
    {
        var f = new TestDb();
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var svc = new NotificationService(db, f.Clock);
        await svc.RaiseAsync("cancel", "إلغاء", "تفصيل");
        await svc.RaiseAsync("unlock", "فتح قفل", "تفصيل");

        Assert.Single(await svc.RecentAsync(kind: "cancel"));
        Assert.Equal("إلغاء تذكرة", NotificationService.ArabicOf("cancel"));
        Assert.Equal("فتح قفل حساب", NotificationService.ArabicOf("unlock"));
    }

    [Fact(DisplayName = "التقرير الليلي يجمع أرقام اليوم من البيانات المسجّلة")]
    public async Task Nightly_Report_Numbers()
    {
        var f = new TestDb(new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc));
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, f, capacity: 40, price: 100m);
        var trip = await db.Trips.FirstAsync(t => t.Id == ids.TripId);
        var office = await db.Offices.FirstAsync(o => o.Id == ids.OfficeId);

        db.Tickets.AddRange(
            new Ticket { TicketNumber = "N1", TripId = trip.Id, SeatNumber = 1, PassengerName = "أ", PassengerPhone = "01000000001", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, IssuedAtUtc = new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc), IssuedByUserId = 1, OfficeId = office.Id },
            new Ticket { TicketNumber = "N2", TripId = trip.Id, SeatNumber = 2, PassengerName = "ب", PassengerPhone = "01000000002", Price = 150m, PaidAmount = 150m, Status = TicketStatus.Issued, IssuedAtUtc = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc), IssuedByUserId = 1, OfficeId = office.Id },
            new Ticket { TicketNumber = "N3", TripId = trip.Id, SeatNumber = 3, PassengerName = "ج", PassengerPhone = "01000000003", Price = 100m, PaidAmount = 0m, Status = TicketStatus.Cancelled, IssuedAtUtc = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc), IssuedByUserId = 1, OfficeId = office.Id });
        await db.SaveChangesAsync();

        var svc = new NightlyReportService(db, f.Clock, new NotificationService(db, f.Clock));
        var r = await svc.BuildAsync(new DateTime(2026, 12, 26));

        Assert.Equal(2, r.Tickets);
        Assert.Equal(250m, r.Revenue);
        Assert.Equal(1, r.Cancelled);
        Assert.Contains("250", r.Text);
    }

    [Fact(DisplayName = "حفظ التقرير يضعه في لوحة الإشعارات بنوع nightly")]
    public async Task Save_Nightly_Adds_Notification()
    {
        var f = new TestDb();
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var notifications = new NotificationService(db, f.Clock);
        var svc = new NightlyReportService(db, f.Clock, notifications);

        await svc.BuildAndStoreAsync(null);
        var rows = await notifications.RecentAsync(kind: "nightly");
        Assert.Single(rows);
        Assert.Equal("info", rows[0].Severity);
    }
}

/// <summary>بند ٨ (وللمدير): عزل الإشعارات — المدير يرى أحداث مكاتبه فقط، والمالك يرى الكل.</summary>
public class NotificationScopeTests
{
    [Fact(DisplayName = "المدير لا يرى إشعار مكتب آخر، والمالك يراه")]
    public async Task Manager_Sees_Own_Office_Only()
    {
        var f = new TestDb();
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var svc = new NotificationService(db, f.Clock);

        await svc.RaiseAsync("cancel", "إلغاء في جهينة", "تفصيل", officeId: 38);
        await svc.RaiseAsync("cancel", "إلغاء في طهطا", "تفصيل", officeId: 37);
        await svc.RaiseAsync("backup_fail", "فشل نسخة", "عام بلا مكتب");

        var owner = NotificationService.Scope.For(Role.Owner, null, null);
        var manager = NotificationService.Scope.For(Role.Manager, null, 38);

        var ownerRows = await svc.RecentAsync(owner, 100);
        var managerRows = await svc.RecentAsync(manager, 100);

        Assert.Equal(3, ownerRows.Count);
        Assert.Single(managerRows);
        Assert.Equal("إلغاء في جهينة", managerRows[0].Title);
        Assert.Equal(3, await svc.UnreadCountAsync(owner));
        Assert.Equal(1, await svc.UnreadCountAsync(manager));
    }

    [Fact(DisplayName = "مدير بلا مكتب محدد يرى كل الإشعارات (كالمالك)")]
    public async Task Manager_Without_Office_Sees_All()
    {
        var f = new TestDb();
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var svc = new NotificationService(db, f.Clock);
        await svc.RaiseAsync("cancel", "جهينة", "x", officeId: 38);
        await svc.RaiseAsync("backup_fail", "فشل نسخة", "عام");

        var scope = NotificationService.Scope.For(Role.Manager, null, null);
        Assert.True(scope.All);
        Assert.Equal(2, (await svc.RecentAsync(scope, 100)).Count);
    }

    [Fact(DisplayName = "نطاق المكاتب من شاشة الصلاحيات يُحترم: مدير بمكتبين يرى الاثنين فقط")]
    public async Task Manager_Scope_List()
    {
        var f = new TestDb();
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var svc = new NotificationService(db, f.Clock);

        await svc.RaiseAsync("cancel", "جهينة", "x", officeId: 38);
        await svc.RaiseAsync("cancel", "طهطا", "x", officeId: 37);
        await svc.RaiseAsync("cancel", "المرج", "x", officeId: 33);

        var scope = NotificationService.Scope.For(Role.Manager, "38,37", null);
        var rows = await svc.RecentAsync(scope, 100);

        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, r => r.Title == "المرج");
    }
}
