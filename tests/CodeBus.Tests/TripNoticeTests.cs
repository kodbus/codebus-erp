using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تنبيه وصول الحافلة وتأخرها (أمر المالك ٢٦ ديسمبر): يصل لمكاتب الخط، لا يمنع إقلاعًا ولا بيعًا،
/// ويُلغى بحالة بلا حذف. الاختبار على قاعدة معزولة في /tmp.
/// </summary>
public class TripNoticeTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc); }

    private static async Task<(CodeBusDbContext Db, TripNoticeService Svc, Actor Office, Actor Other, Trip Trip, Bus Bus)> SetupAsync(Clock clock)
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-notice-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        var o1 = new Office { Code = "N1", Name = "مكتب الخط", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        var o2 = new Office { Code = "N2", Name = "مكتب آخر", Group = "cairo", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var u1 = new AppUser { UserName = "clerkN", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o1.Id };
        var u2 = new AppUser { UserName = "clerkX", FullName = "موظف آخر", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = o2.Id };
        db.Users.AddRange(u1, u2);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = o1.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.Add(bus);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-NT", LineName = "طهطا - رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = clock.UtcNow.AddHours(1), OfficeId = o1.Id, BusId = bus.Id, SeatCapacity = 50,
            TicketPrice = 100m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return (db, new TripNoticeService(db, clock, new AuditService(db, clock)),
            new Actor(u1.Id, "clerkN", Role.BookingClerk, "اختبار", o1.Id),
            new Actor(u2.Id, "clerkX", Role.BookingClerk, "اختبار", o2.Id), trip, bus);
    }

    [Fact(DisplayName = "«الحافلة وصلت» و«تأخرت ٣٠ دقيقة» يُسجَّلان ويصلان لمكتب الخط مع تنبيه، بلا منع بيع أو إقلاع")]
    public async Task Arrival_and_delay_are_recorded_and_notified_without_blocking()
    {
        var clock = new Clock();
        var (db, svc, office, other, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        Assert.True((await svc.RaiseAsync(office, trip.Id, "arrived", 0, "وصلت المحطة")).Ok);
        clock.UtcNow = clock.UtcNow.AddMinutes(20);
        Assert.True((await svc.RaiseAsync(office, trip.Id, "delayed", 30, "زحام على الطريق")).Ok);

        var rows = await svc.RecentAsync(office);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Kind == "arrived");
        var delayed = rows.First(r => r.Kind == "delayed");
        Assert.Equal(30, delayed.DelayMinutes);

        var notif = await db.OwnerNotifications.AsNoTracking().FirstOrDefaultAsync(n => n.Kind == "trip_notice");
        Assert.NotNull(notif);

        // لا يمنع البيع ولا يقلب حالة الرحلة
        var after = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Equal(TripStatus.Scheduled, after.Status);
        var clerkUser = await db.Users.AsNoTracking().FirstAsync(u => u.UserName == "clerkN");
        var booking = await new BookingService(db, clock, new AuditService(db, clock)).BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب بعد تنبيه", PassengerPhone = "01000000005", PaidCash = 100m
        }, new Actor(clerkUser.Id, "clerkN", Role.BookingClerk, "اختبار", office.OfficeId));
        Assert.True(booking.Succeeded, booking.Error);
    }

    [Fact(DisplayName = "مكتب آخر لا يرى تنبيهات مكتب الخط، والإلغاء بحالة بلا حذف")]
    public async Task Other_office_cannot_see_or_cancel_and_cancel_keeps_row()
    {
        var clock = new Clock();
        var (db, svc, office, other, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        Assert.True((await svc.RaiseAsync(office, trip.Id, "delayed", 45, null)).Ok);
        Assert.Empty(await svc.RecentAsync(other));

        var row = (await svc.RecentAsync(office))[0];
        Assert.False((await svc.CancelAsync(other, row.Id, "محاولة")).Ok);
        Assert.False((await svc.CancelAsync(office, row.Id, "")).Ok);
        Assert.True((await svc.CancelAsync(office, row.Id, "أُبلغ بالخطأ")).Ok);

        var after = (await svc.RecentAsync(office))[0];
        Assert.Equal("canceled", after.Status);
        Assert.Contains("أُبلغ بالخطأ", after.Note!);
        Assert.Equal(1, await db.TripNotices.CountAsync());
    }

    [Fact(DisplayName = "تأخير بلا دقائق أو بأكثر من ٦٠٠ مرفوض، والرحلة الملغاة لا تُنبَّه")]
    public async Task Invalid_delay_and_cancelled_trip_are_rejected()
    {
        var clock = new Clock();
        var (db, svc, office, other, trip, bus) = await SetupAsync(clock);
        using var _ = db;

        Assert.False((await svc.RaiseAsync(office, trip.Id, "delayed", 0, null)).Ok);
        Assert.False((await svc.RaiseAsync(office, trip.Id, "delayed", 601, null)).Ok);
        var t = await db.Trips.FirstAsync(x => x.Id == trip.Id);
        t.Status = TripStatus.Cancelled;
        await db.SaveChangesAsync();
        Assert.False((await svc.RaiseAsync(office, trip.Id, "arrived", 0, null)).Ok);
        Assert.Equal(0, await db.TripNotices.CountAsync());
    }
}
