using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٦ — «تغيير الجدول ومعرفة المتأثرين».
/// تغيير موعد الرحلة يحفظ الموعد السابق على كل تذكرة صادرة، ويُظهر أصحابها في قائمة المتأثرين
/// بالاسم والكرسي والهاتف والموعدين السابق والجديد — ومن مكتب آخر لا يراها.
/// </summary>
public class ScheduleAffectedTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, SeedIds ids, TripService trips, BookingService booking, Actor owner, Actor clerk)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 7, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fx, capacity: 12, price: 100m);
        var owner = await db.Users.FirstAsync(u => u.Id == ids.OwnerId);
        var clerk = await db.Users.FirstAsync(u => u.Id == ids.ClerkId);
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, ids, new TripService(db, fx.Clock, audit), new BookingService(db, fx.Clock, audit),
            ids.As(owner.Id, owner.UserName, Role.Owner),
            ids.As(clerk.Id, clerk.UserName, Role.BookingClerk, ids.OfficeId));
    }

    private static CreateTripRequest Edit(int busId, int driverId, string date, string time, decimal price = 100m) => new()
    {
        LineName = "القاهرة - الإسكندرية", OriginCity = "القاهرة", DestinationCity = "الإسكندرية",
        Date = date, Time = time, BusId = busId, DriverId = driverId,
        SeatCapacity = 12, TicketPrice = price, DurationMinutes = 180
    };

    [Fact(DisplayName = "البند ٦: تغيير موعد الرحلة يحفظ الموعد السابق على التذاكر ويُظهر الركاب المتأثرين بالموعدين، ويُسجَّل في التدقيق")]
    public async Task Change_Schedule_Lists_Affected_Passengers()
    {
        var (fx, db, ids, trips, booking, owner, clerk) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        for (var seat = 1; seat <= 3; seat++)
        {
            var r = await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = ids.TripId, SeatNumber = seat,
                PassengerName = "راكب " + seat, PassengerPhone = "0100000000" + seat
            }, clerk);
            Assert.True(r.Succeeded, r.Error);
        }
        var before = (await db.Trips.AsNoTracking().FirstAsync(t => t.Id == ids.TripId)).DepartureAtUtc;

        // الموعد يتغيّر من ٠٨:٠٠ إلى ١١:٣٠ في نفس اليوم — تغيير جدول حقيقي.
        var upd = await trips.UpdateAsync(owner, ids.TripId, Edit(ids.BusId, ids.DriverId, "2026-12-25", "11:30"));
        Assert.True(upd.Succeeded, upd.Error);

        var rows = await trips.ScheduleAffectedAsync(owner, ids.TripId);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.SeatNumber).ToArray());
        Assert.Equal(new[] { "راكب 1", "راكب 2", "راكب 3" }, rows.Select(r => r.PassengerName).ToArray());
        Assert.All(rows, r =>
        {
            Assert.Equal(before, r.PreviousDepartureUtc);          // الموعد السابق محفوظ على التذكرة
            Assert.NotNull(r.ChangedAtUtc);
            Assert.Equal(owner.UserName, r.ChangedBy);
            Assert.StartsWith("0100000000", r.PassengerPhone);     // الهاتف متاح لرسالة الإبلاغ
        });

        // التذكرة نفسها تحمل التغيير (مصدر واحد للبيانات).
        var ticket = await db.Tickets.AsNoTracking().FirstAsync(t => t.TripId == ids.TripId && t.SeatNumber == 1);
        Assert.Equal(before, ticket.PreviousDepartureAtUtc);
        Assert.NotNull(ticket.ScheduleChangedAtUtc);

        // وتُسجَّل في التدقيق.
        var audit = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.EntityType == "Trip" && a.EntityId == ids.TripId.ToString() && a.Action == "تعديل رحلة");
        Assert.NotNull(audit);
    }

    [Fact(DisplayName = "البند ٦: تعديل الرحلة بلا تغيير الموعد لا يلمس التذاكر ولا يُظهر أحدًا متأثرًا")]
    public async Task Same_Schedule_Leaves_No_Affected()
    {
        var (fx, db, ids, trips, booking, owner, clerk) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        Assert.True((await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 4, PassengerName = "راكب بلا تغيير", PassengerPhone = "01000000009"
        }, clerk)).Succeeded);

        var upd = await trips.UpdateAsync(owner, ids.TripId, Edit(ids.BusId, ids.DriverId, "2026-12-25", "08:00", 120m));
        Assert.True(upd.Succeeded, upd.Error);

        Assert.Empty(await trips.ScheduleAffectedAsync(owner, ids.TripId));
        var ticket = await db.Tickets.AsNoTracking().FirstAsync(t => t.TripId == ids.TripId);
        Assert.Null(ticket.PreviousDepartureAtUtc);
        Assert.Null(ticket.ScheduleChangedAtUtc);
    }

    [Fact(DisplayName = "البند ٦: قائمة المتأثرين محجوبة عن مكتب آخر وتعود فارغة")]
    public async Task Affected_Hidden_From_Other_Office()
    {
        var (fx, db, ids, trips, booking, owner, clerk) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        Assert.True((await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 5, PassengerName = "راكب مكتب أول", PassengerPhone = "01000000010"
        }, clerk)).Succeeded);
        Assert.True((await trips.UpdateAsync(owner, ids.TripId, Edit(ids.BusId, ids.DriverId, "2026-12-25", "13:00"))).Succeeded);

        var clerk2 = await db.Users.FirstAsync(u => u.Id == ids.Clerk2Id);
        var other = ids.As(clerk2.Id, clerk2.UserName, Role.BookingClerk, ids.Office2Id);
        Assert.Empty(await trips.ScheduleAffectedAsync(other, ids.TripId));
    }
}
