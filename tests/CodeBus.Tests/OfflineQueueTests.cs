using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مواصفة المالك ٢٦ ديسمبر: الحجز بلا اتصال على مقاعد مكتب الموظف، والمزامنة عند العودة،
/// والتعارض يُحفظ «معلّقًا للمراجعة» بلا إلغاء ولا كتابة فوق حجز أحد.
/// </summary>
public class OfflineQueueTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Office Office, Trip Trip)> SetupAsync(int officeCount = 1)
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "مكتب الموظف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "emp1", FullName = "موظف الحجز", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "emp1", Role.BookingClerk, "اختبار", office.Id);

        var trip = new Trip
        {
            OfficeId = office.Id, Code = "OQ-1", LineName = "جهينة ← المرج", OriginCity = "جهينة",
            DestinationCity = "المرج", BusNumber = "500", DepartureAtUtc = fx.Clock.UtcNow.AddHours(3),
            Status = TripStatus.Scheduled, SeatCapacity = 40, TicketPrice = 100m, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return (fx, db, actor, office, trip);
    }

    private static OfflineQueueService Queue(CodeBusDbContext db, TestDb fx)
    {
        var audit = new AuditService(db, fx.Clock);
        return new OfflineQueueService(db, new BookingService(db, fx.Clock, audit), audit, fx.Clock);
    }

    [Fact(DisplayName = "حجز بلا اتصال ثم مزامنة: تذكرة واحدة صحيحة بوقت الإصدار الأصلي")]
    public async Task Offline_Booking_Syncs_With_Original_Issue_Time()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var originalTime = new DateTime(2026, 12, 26, 6, 45, 0, DateTimeKind.Utc); // حجز قبل ساعتين من المزامنة
        var results = await Queue(db, fx).SyncAsync(actor, new[]
        {
            new OfflineTicket
            {
                ClientId = "dev-1-001", TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب بلا شبكة",
                PassengerPhone = "01000000555", PaidAmount = 100m, PayMethod = "cash",
                EmployeeName = "موظف الحجز", IssuedAtUtc = originalTime
            }
        });

        Assert.Single(results);
        Assert.Equal(OfflineQueueService.Issued, results[0].Status);
        db.ChangeTracker.Clear();
        var ticket = await db.Tickets.AsNoTracking().SingleAsync(t => t.TripId == trip.Id);
        Assert.Equal(TicketStatus.Issued, ticket.Status);
        Assert.Equal(originalTime, ticket.IssuedAtUtc);           // وقت الحجز لا وقت المزامنة
        Assert.Equal(5, ticket.SeatNumber);
        Assert.Equal(100m, ticket.PaidAmount);
        Assert.Equal(1, await db.SeatAllocations.AsNoTracking().CountAsync(a => a.TripId == trip.Id && a.SeatNumber == 5));
    }

    [Fact(DisplayName = "المقعد نفسه من جهازين: الأول يُصدر والثاني يُحفظ معلّقًا للمراجعة بلا إلغاء")]
    public async Task Same_Seat_Two_Devices_Second_Goes_Pending_Review()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var queue = Queue(db, fx);
        var first = await queue.SyncAsync(actor, new[]
        {
            new OfflineTicket { ClientId = "dev-A", TripId = trip.Id, SeatNumber = 7, PassengerName = "أول جهاز",
                PassengerPhone = "01000000111", PaidAmount = 100m, IssuedAtUtc = fx.Clock.UtcNow.AddMinutes(-30) }
        });
        var second = await queue.SyncAsync(actor, new[]
        {
            new OfflineTicket { ClientId = "dev-B", TripId = trip.Id, SeatNumber = 7, PassengerName = "ثاني جهاز",
                PassengerPhone = "01000000222", PaidAmount = 100m, IssuedAtUtc = fx.Clock.UtcNow.AddMinutes(-25) }
        });

        Assert.Equal(OfflineQueueService.Issued, first[0].Status);
        Assert.Equal(OfflineQueueService.Pending, second[0].Status);

        db.ChangeTracker.Clear();
        var issued = await db.Tickets.AsNoTracking().SingleAsync(t => t.Status == TicketStatus.Issued);
        var pending = await db.Tickets.AsNoTracking().SingleAsync(t => t.Status == TicketStatus.PendingReview);
        Assert.Equal("أول جهاز", issued.PassengerName);
        Assert.Equal("ثاني جهاز", pending.PassengerName);          // لم يُلغَ ولم يُكتب فوق الأول
        Assert.Equal(7, pending.SeatNumber);
        Assert.Equal(fx.Clock.UtcNow.AddMinutes(-25), pending.IssuedAtUtc);
        // الأول وحده يملك تخصيص المقعد
        Assert.Equal(1, await db.SeatAllocations.AsNoTracking().CountAsync(a => a.TripId == trip.Id && a.SeatNumber == 7));
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("معلّق للمراجعة")).FirstOrDefaultAsync();
        Assert.NotNull(log);
    }

    [Fact(DisplayName = "حجز بلا اتصال على مقاعد مكتب آخر يُرفض برسالة عربية")]
    public async Task Offline_Booking_Outside_Own_Office_Is_Rejected()
    {
        var (fx, db, actor, office, _) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var otherOffice = new Office { Code = "OF2", Name = "مكتب آخر", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(otherOffice);
        await db.SaveChangesAsync();
        var otherTrip = new Trip
        {
            OfficeId = otherOffice.Id, Code = "OQ-2", LineName = "خط آخر", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "600", DepartureAtUtc = fx.Clock.UtcNow.AddHours(4), Status = TripStatus.Scheduled,
            SeatCapacity = 40, TicketPrice = 100m, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(otherTrip);
        await db.SaveChangesAsync();

        var results = await Queue(db, fx).SyncAsync(actor, new[]
        {
            new OfflineTicket { ClientId = "dev-X", TripId = otherTrip.Id, SeatNumber = 1, PassengerName = "راكب",
                PassengerPhone = "01000000333", PaidAmount = 100m, IssuedAtUtc = fx.Clock.UtcNow }
        });

        Assert.Single(results);
        Assert.Equal(OfflineQueueService.Rejected, results[0].Status);
        Assert.Contains("خارج نطاق مكتبك", results[0].Message);
        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == otherTrip.Id));
    }
}
