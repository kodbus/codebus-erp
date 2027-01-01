using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب دعم من المكتب (أمر المالك ٢٦ ديسمبر — الفكرة ٦): يُسجَّل ويُنبَّه، والإدارة ترد، ويُغلق بحالة بلا حذف،
/// والمكتب لا يرى إلا طلباته.
/// </summary>
public class SupportRequestTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc); }

    private static async Task<(CodeBusDbContext Db, SupportRequestService Svc, Actor Owner, Actor ClerkA, Actor ClerkB, Trip Trip)> SetupAsync(Clock clock)
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-support-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        var a = new Office { Code = "SA", Name = "مكتب أ", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        var b = new Office { Code = "SB", Name = "مكتب ب", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = a.Id };
        var ca = new AppUser { UserName = "ca", FullName = "موظف أ", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = a.Id };
        var cb = new AppUser { UserName = "cb", FullName = "موظف ب", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = b.Id };
        db.Users.AddRange(owner, ca, cb);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = a.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-SUP", LineName = "طهطا - رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = clock.UtcNow.AddHours(1), OfficeId = a.Id, BusId = bus.Id, SeatCapacity = 50,
            TicketPrice = 100m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return (db, new SupportRequestService(db, clock, new AuditService(db, clock)),
            new Actor(owner.Id, "owner", Role.Owner, "اختبار", a.Id),
            new Actor(ca.Id, "ca", Role.BookingClerk, "اختبار", a.Id),
            new Actor(cb.Id, "cb", Role.BookingClerk, "اختبار", b.Id), trip);
    }

    [Fact(DisplayName = "طلب الدعم يُسجَّل برقم الرحلة والراكب ويُنَبَّه به، والوصف القصير مرفوض")]
    public async Task Request_is_recorded_and_notified_and_short_problem_rejected()
    {
        var clock = new Clock();
        var (db, svc, owner, ca, cb, trip) = await SetupAsync(clock);
        using var _ = db;

        Assert.False((await svc.CreateAsync(ca, trip.Id, "راكب", "خطأ", null)).Ok);
        var r = await svc.CreateAsync(ca, trip.Id, "أحمد", "الطابعة لا تطبع التذكرة", "01000000000");
        Assert.True(r.Ok, r.Message);

        var rows = await svc.ListAsync(ca);
        Assert.Single(rows);
        Assert.Equal("T-SUP", rows[0].TripCode);
        Assert.Equal("أحمد", rows[0].Passenger);
        Assert.Equal("open", rows[0].Status);

        var notif = await db.OwnerNotifications.AsNoTracking().FirstOrDefaultAsync(n => n.Kind == "support");
        Assert.NotNull(notif);
        var logs = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "SupportRequest").ToListAsync();
        Assert.Single(logs);
    }

    [Fact(DisplayName = "مكتب آخر لا يرى الطلب، والرد من الإدارة، والإغلاق بحالة بلا حذف")]
    public async Task Other_office_does_not_see_and_close_keeps_row()
    {
        var clock = new Clock();
        var (db, svc, owner, ca, cb, trip) = await SetupAsync(clock);
        using var _ = db;

        await svc.CreateAsync(ca, trip.Id, null, "مشكلة في الخزنة لا تُقفل", null);
        Assert.Empty(await svc.ListAsync(cb));
        Assert.Single(await svc.ListAsync(owner));

        var row = (await svc.ListAsync(ca))[0];
        Assert.False((await svc.AnswerAsync(ca, row.Id, "رد من مكتب")).Ok);   // الرد من الإدارة فقط
        Assert.True((await svc.AnswerAsync(owner, row.Id, "أعد تشغيل الشاشة")).Ok);
        Assert.Equal("answered", (await svc.ListAsync(owner))[0].Status);

        Assert.True((await svc.CloseAsync(owner, row.Id)).Ok);
        var after = (await svc.ListAsync(owner))[0];
        Assert.Equal("closed", after.Status);
        Assert.Equal(1, await db.SupportRequests.CountAsync());   // لا حذف
    }
}
