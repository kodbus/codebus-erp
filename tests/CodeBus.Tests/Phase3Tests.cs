using System.Text;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>التعديل والتعطيل (بلا حذف)، نقل المستخدم بين المكاتب، التقارير، وتصدير CSV.</summary>
public class Phase3Tests
{
    [Fact(DisplayName = "تعديل المكتب يعمل، ولا يُغلق مكتب به مستخدمون نشطون")]
    public async Task Office_EditAndClose()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var offices = new OfficeService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        Assert.True((await offices.UpdateAsync(owner, ids.OfficeId, "مكتب الجيزة الرئيسي", "0222222222", "شارع الهرم")).Succeeded);
        var updated = await offices.FindAsync(ids.OfficeId);
        Assert.Equal("مكتب الجيزة الرئيسي", updated!.Name);
        Assert.Equal("0222222222", updated.Phone);

        var closeWithUsers = await offices.SetActiveAsync(owner, ids.OfficeId, false);
        Assert.False(closeWithUsers.Succeeded);
        Assert.Equal("office_has_users", closeWithUsers.Code);

        var emptyOffice = new Office { Code = "OFF-09", Name = "مكتب جديد", IsActive = true, CreatedAtUtc = fixture.Clock.UtcNow };
        db.Offices.Add(emptyOffice);
        await db.SaveChangesAsync();
        Assert.True((await offices.SetActiveAsync(owner, emptyOffice.Id, false)).Succeeded);
        Assert.False((await offices.FindAsync(emptyOffice.Id))!.IsActive);
        Assert.NotNull(await offices.FindAsync(emptyOffice.Id));
    }

    [Fact(DisplayName = "لا تُوقف حافلة أو سائق له رحلة مجدولة قادمة، ويُقبل الإيقاف بعد إلغائها")]
    public async Task Fleet_DeactivateRules()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var fleet = new FleetService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var trips = new TripService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        Assert.Equal("bus_has_trips", (await fleet.SetBusActiveAsync(owner, ids.BusId, false)).Code);
        Assert.Equal("driver_has_trips", (await fleet.SetDriverActiveAsync(owner, ids.DriverId, false)).Code);

        Assert.True((await trips.ChangeStatusAsync(owner, ids.TripId, TripStatus.Cancelled)).Succeeded);
        Assert.True((await fleet.SetBusActiveAsync(owner, ids.BusId, false)).Succeeded);
        Assert.True((await fleet.SetDriverActiveAsync(owner, ids.DriverId, false)).Succeeded);

        Assert.True((await fleet.UpdateBusAsync(owner, ids.BusId, "101-أ", 52, "VIP")).Succeeded);
        var bus = await db.Buses.FindAsync(ids.BusId);
        Assert.Equal("101-أ", bus!.Number);
        Assert.Equal(52, bus.SeatCapacity);

        Assert.True((await fleet.UpdateDriverAsync(owner, ids.DriverId, "حسن عبد العال محمد", "01000000009", "DL-999")).Succeeded);
        var driver = await db.Drivers.FindAsync(ids.DriverId);
        Assert.Equal("01000000009", driver!.Phone);
    }

    [Fact(DisplayName = "نقل مستخدم إلى مكتب آخر يغيّر مكتبه ويُسجّل في التدقيق، والمالك محمي")]
    public async Task User_EditAndMoveOffice()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture);
        var auth = new AuthService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var owner = ids.As(ids.OwnerId, "owner", Role.Owner);

        Assert.True((await auth.UpdateUserAsync(owner, ids.ClerkId, "سارة مصطفى محمود", "01555555555", Role.Supervisor, ids.Office2Id)).Succeeded);
        var user = await auth.FindByIdAsync(ids.ClerkId);
        Assert.Equal(ids.Office2Id, user!.OfficeId);
        Assert.Equal(Role.Supervisor, user.Role);
        Assert.Equal("سارة مصطفى محمود", user.FullName);

        // صيغة التدقيق صارت تفصّل النقل: «النقل: مكتب أ ← مكتب ب» (بند تسجيل تغيير الصلاحيات، ٢٧ ديسمبر).
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "تعديل مستخدم" && a.Details.Contains("النقل: ")));
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "تعديل مستخدم" && a.Details.Contains("←")));

        Assert.Equal("owner_protected", (await auth.UpdateUserAsync(owner, ids.OwnerId, "اسم جديد", null, Role.Manager, ids.OfficeId)).Code);
        Assert.Equal("owner_protected", (await auth.UpdateUserAsync(owner, ids.ClerkId, "اسم", null, Role.Owner, ids.OfficeId)).Code);
        Assert.Equal("office_required", (await auth.UpdateUserAsync(owner, ids.ClerkId, "اسم", null, Role.BookingClerk, null)).Code);
    }

    [Fact(DisplayName = "كشف الخزينة اليومي وكشف المبيعات وكشف الرحلة: أرقام صحيحة ومفصولة بالمكتب")]
    public async Task Reports_AreCorrectAndScoped()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var reports = new ReportService(db);
        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        var clerk2 = ids.As(ids.Clerk2Id, "clerk2", Role.BookingClerk, ids.Office2Id);

        for (var seat = 1; seat <= 3; seat++)
            Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = seat, PassengerName = "راكب " + seat }, clerk)).Succeeded);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.Trip2Id, SeatNumber = 1, PassengerName = "راكب الإسكندرية" }, clerk2)).Succeeded);

        var day = new DateTime(2026, 12, 20);
        var dailyMain = await reports.DailyTreasuryAsync(clerk, null, day);
        Assert.Equal(300m, dailyMain.TotalIn);
        Assert.Equal(300m, dailyMain.Balance);
        Assert.Equal(3, dailyMain.Items.Count);
        Assert.All(dailyMain.Items, item => Assert.Equal(ids.OfficeId, item.OfficeId));

        var dailyAll = await reports.DailyTreasuryAsync(ids.As(ids.OwnerId, "owner", Role.Owner), null, day);
        Assert.Equal(400m, dailyAll.TotalIn);
        Assert.Equal(4, dailyAll.Items.Count);

        var statement = await reports.TripStatementAsync(clerk, ids.TripId);
        Assert.NotNull(statement);
        Assert.Equal(3, statement!.IssuedCount);
        Assert.Equal(300m, statement.Revenue);
        Assert.Null(await reports.TripStatementAsync(clerk2, ids.TripId));

        var sales = await reports.OfficeSalesAsync(ids.As(ids.OwnerId, "owner", Role.Owner), null, day, day);
        Assert.Equal(4, sales.IssuedCount);
        Assert.Equal(400m, sales.Revenue);
        Assert.Single(sales.ByDay);
    }

    [Fact(DisplayName = "تصدير CSV: ترميز UTF-8 مع BOM، عنوان عربي، وعدد أسطر صحيح")]
    public async Task Csv_HasBomAndArabic()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, price: 100m);
        var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var clerk = ids.As(ids.ClerkId, "clerk", Role.BookingClerk, ids.OfficeId);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 4, PassengerName = "راكب التصدير" }, clerk)).Succeeded);

        var rows = await booking.SearchTicketsAsync(ids.OfficeId, null);
        var bytes = Csv.Build(new[] { "رقم التذكرة", "الراكب" }, rows.Select(r => new[] { r.Ticket.TicketNumber, r.Ticket.PassengerName }));

        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("رقم التذكرة,الراكب", text);
        Assert.Contains("راكب التصدير", text);
        Assert.Equal(2, text.TrimEnd('\r', '\n').Split('\n').Length);
    }
}
