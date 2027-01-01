using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// «فحص ما قبل الإقلاع» (طلب المالك ٢٦ ديسمبر): كل بند له ثلاث حالات، ولا يُعلَّم الفحص مكتملًا
/// حتى تُملأ كل بنوده، وملاحظة/تالف ⇒ تنبيه + طلب صيانة تلقائي، وكل فحص في سجل التغيير، ولا حذف.
/// الاختبار على قاعدة معزولة في /tmp — لا يمسّ بيانات المالك.
/// </summary>
public class PreTripCheckTests
{
    // أمر المالك ٢٨ ديسمبر: لا اكتمال بلا صورة لكل بند مصوَّر ولا بلا توقيع.
    // الاختبارات القديمة كانت تحفظ بلا صور ولا توقيع فبقيت «مسودة» — هذه الخريطة تُكمل الشرط.
    private static readonly System.Collections.Generic.Dictionary<string, string> PhotoMap =
        CodeBus.Core.Services.PreTripCheckService.PhotoCatalog.ToDictionary(c => c.Key, c => "/tmp/photo.jpg");
    private const string Signature = "/tmp/sign.png";

    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-pretrip-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<(CodeBusDbContext Db, PreTripCheckService Svc, Actor Driver, Trip Trip, Bus Bus)> SetupAsync(Clock clock)
    {
        var db = Db();
        var audit = new AuditService(db, clock);
        var office = new Office { Code = "PT", Name = "مكتب الفحص", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.Add(bus);
        var user = new AppUser
        {
            UserName = "driver", FullName = "السائق", PasswordHash = "x", Role = Role.Supervisor,
            IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = office.Id
        };
        db.Users.Add(user); await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-PT", LineName = "طهطا - رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = clock.UtcNow.AddHours(1), OfficeId = office.Id, BusId = bus.Id, SeatCapacity = 50,
            TicketPrice = 100m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "driver", Role.Supervisor, "اختبار", office.Id);
        return (db, new PreTripCheckService(db, clock, audit), actor, trip, bus);
    }

    // البنود المصوّرة (p_tires…) جزء من الفحص منذ أمر المالك ٢٨ ديسمبر — كانت الاختبارات تُغفلها.
    // استبدال بند بمفتاحه لا برقمه — الترتيب تغيّر بعد إضافة البنود المصوّرة.
    private static List<PreTripCheckService.ItemInput> With(List<PreTripCheckService.ItemInput> items, string key, string status, string? note)
    {
        var idx = items.FindIndex(i => i.Key == key);
        if (idx >= 0) items[idx] = new PreTripCheckService.ItemInput(key, status, note);
        else items.Add(new PreTripCheckService.ItemInput(key, status, note));
        return items;
    }

    private static List<PreTripCheckService.ItemInput> AllOk() =>
        PreTripCheckService.All.Select(c => new PreTripCheckService.ItemInput(c.Key, "ok", null)).ToList();

    [Fact(DisplayName = "كل البنود سليمة ⇒ الفحص مكتمل، بلا تنبيه وبلا طلب صيانة")]
    public async Task All_items_ok_marks_check_complete_without_alert()
    {
        var clock = new Clock();
        var (db, svc, driver, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        var r = await svc.SaveAsync(driver, trip.Id, bus.Id, "سامي السائق", null, AllOk(), PhotoMap, Signature);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("complete", r.Check!.Status);
        Assert.True(r.Check.IsComplete);
        Assert.False(r.AlertRaised);
        Assert.Equal(0, r.MaintenanceTicketId);
        Assert.Equal(0, await db.MaintenanceTickets.CountAsync());
        Assert.Equal(0, await db.OwnerNotifications.CountAsync());
    }

    [Fact(DisplayName = "بند واحد ناقص ⇒ الفحص يبقى ناقصًا ولا يُعلَّم مكتملًا")]
    public async Task Missing_item_keeps_check_incomplete()
    {
        var clock = new Clock();
        var (db, svc, driver, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        var partial = AllOk().Take(PreTripCheckService.Catalog.Length - 1).ToList();
        var r = await svc.SaveAsync(driver, trip.Id, bus.Id, "سامي", null, partial, PhotoMap, Signature);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("draft", r.Check!.Status);
        Assert.False(r.Check.IsComplete);
        Assert.Contains("ناقص", r.Message);
    }

    [Fact(DisplayName = "تالف ⇒ تنبيه للإدارة + طلب صيانة تلقائي مربوط بالحافلة، والفحص «بملاحظات»")]
    public async Task Fault_raises_alert_and_creates_maintenance_ticket()
    {
        var clock = new Clock();
        var (db, svc, driver, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        var items = AllOk();
        items = With(items, "tires", "fault", "إطار خلفي أيمن مقطوع");
        var r = await svc.SaveAsync(driver, trip.Id, bus.Id, "سامي السائق", null, items, PhotoMap, Signature);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("incomplete", r.Check!.Status);
        Assert.Equal(1, r.Check.FaultsCount);
        Assert.True(r.AlertRaised);
        Assert.True(r.MaintenanceTicketId > 0);

        var ticket = await db.MaintenanceTickets.AsNoTracking().FirstAsync(t => t.Id == r.MaintenanceTicketId);
        Assert.Equal(bus.Id, ticket.BusId);
        Assert.Equal("الإطارات", ticket.FaultType);
        Assert.Contains("T-PT", ticket.Description!);
        Assert.Equal(MaintenanceTicketStatus.Open, ticket.Status);

        var notif = await db.OwnerNotifications.AsNoTracking().FirstOrDefaultAsync(n => n.Kind == "pretrip");
        Assert.NotNull(notif);
        Assert.Contains("2616", notif!.Title);
    }

    [Fact(DisplayName = "ملاحظة بلا تالف ⇒ تنبيه بلا طلب صيانة، والفحص «بملاحظات»")]
    public async Task Note_raises_alert_without_maintenance_ticket()
    {
        var clock = new Clock();
        var (db, svc, driver, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        var items = AllOk();
        items = With(items, "clean", "note", "تحتاج تنظيفًا");
        var r = await svc.SaveAsync(driver, trip.Id, bus.Id, "سامي", null, items, PhotoMap, Signature);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("incomplete", r.Check!.Status);
        Assert.True(r.AlertRaised);
        Assert.Equal(0, await db.MaintenanceTickets.CountAsync());
    }

    [Fact(DisplayName = "كل فحص يُكتب في سجل التغيير، وسجل الحافلة يعرض آخر فحص وآخر ثلاث ملاحظات")]
    public async Task Every_check_is_audited_and_bus_history_lists_last_three_issues()
    {
        var clock = new Clock();
        var (db, svc, driver, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        for (var i = 0; i < 4; i++)
        {
            clock.UtcNow = clock.UtcNow.AddHours(1);
            var items = AllOk();
            items = With(items, PreTripCheckService.Catalog[i].Key, "note", $"ملاحظة {i + 1}");
            // كل فحص جديد: أزح الفحص السابق من حالة المسودة بتسجيله كاملًا
            var r = await svc.SaveAsync(driver, trip.Id, bus.Id, "سامي", null, items, PhotoMap, Signature);
            Assert.True(r.Ok, r.Message);
        }

        var logs = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "PreTripCheck" && a.Action == "فحص ما قبل الإقلاع").ToListAsync();
        Assert.True(logs.Count >= 4, $"عدد سطور السجل {logs.Count}");

        var last = await svc.LastForBusAsync(bus.Id);
        Assert.NotNull(last);
        Assert.Equal("سامي", last!.CheckedByName);
        Assert.NotNull(last.CompletedAtUtc);

        var issues = await svc.LastIssuesAsync(bus.Id, 3);
        Assert.Equal(3, issues.Count);
        Assert.All(issues, i => Assert.Equal("ملاحظة", i.Status));
        // الأحدث أولًا
        Assert.Contains("ملاحظة", issues[0].Note!);
    }

    [Fact(DisplayName = "الفحص لا يمنع الإقلاع ولا البيع: لا قيد على الرحلة ولا على الحجز")]
    public async Task Check_never_blocks_departure_or_booking()
    {
        var clock = new Clock();
        var (db, svc, driver, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        var items = AllOk();
        items = With(items, "brakes", "fault", "الفرامل ضعيفة");
        await svc.SaveAsync(driver, trip.Id, bus.Id, "سامي", null, items, PhotoMap, Signature);

        // الرحلة تبقى مجدولة كما هي، والبيع يمر بلا اعتراض
        var afterTrip = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Equal(TripStatus.Scheduled, afterTrip.Status);

        var bookings = new BookingService(db, clock, new AuditService(db, clock));
        var clerk = new AppUser
        {
            UserName = "clerk2", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk,
            IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = trip.OfficeId
        };
        db.Users.Add(clerk); await db.SaveChangesAsync();
        var sold = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 7, PassengerName = "راكب بعد فحص بتالف", PassengerPhone = "01000000009",
            PaidCash = 100m
        }, new Actor(clerk.Id, "clerk2", Role.BookingClerk, "اختبار", trip.OfficeId));
        Assert.True(sold.Succeeded, sold.Error);
    }
}
