using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ١٠ — إشعار الركاب بتأخر الرحلة:
/// يُحضَّر لكل راكب على تذكرة سارية، ويُستثنى الملغى، ولا يُكرَّر،
/// والرسالة تحمل رقم الرحلة والدقائق والمقعد، وتسجيل الإبلاغ يحدث مرة واحدة.
/// </summary>
public class PassengerDelayTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, PassengerDelayService svc, Actor owner, int tripId)> SetupAsync(DateTime now)
    {
        var fx = new TestDb(now);
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now.Date };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now.Date };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var dep = Fmt.FromCairo(Fmt.ToCairo(now).Date.AddHours(9));
        var trip = new Trip
        {
            Code = "T-DLY", LineName = "طهطا - أسيوط", OriginCity = "سوهاج", DestinationCity = "أسيوط",
            BusNumber = "7", SeatCapacity = 40, TicketPrice = 100m, Status = TripStatus.Scheduled,
            OfficeId = office.Id, DepartureAtUtc = dep, ArrivalAtUtc = dep.AddHours(3),
            CreatedAtUtc = now, CreatedByUserId = owner.Id
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        db.Tickets.AddRange(
            new Ticket { TicketNumber = "T-1", TripId = trip.Id, SeatNumber = 5, PassengerName = "أحمد", PassengerPhone = "01000000005", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, IssuedAtUtc = now, IssuedByUserId = owner.Id, OfficeId = office.Id },
            new Ticket { TicketNumber = "T-2", TripId = trip.Id, SeatNumber = 9, PassengerName = "منى", PassengerPhone = "01000000009", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, IssuedAtUtc = now, IssuedByUserId = owner.Id, OfficeId = office.Id },
            new Ticket { TicketNumber = "T-3", TripId = trip.Id, SeatNumber = 12, PassengerName = "ملغاة", Price = 100m, PaidAmount = 0m, Status = TicketStatus.Cancelled, IssuedAtUtc = now, IssuedByUserId = owner.Id, OfficeId = office.Id });
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "own", Role.Owner, "اختبار");
        return (fx, db, new PassengerDelayService(db, fx.Clock, new AuditService(db, fx.Clock)), actor, trip.Id);
    }

    [Fact(DisplayName = "التأخر: إشعار لكل راكب ساري فقط، والملغى لا يُشعَر، والرسالة فيها الدقائق والمقعد")]
    public async Task Prepare_One_Per_Issued_Ticket()
    {
        var now = new DateTime(2026, 12, 30, 7, 0, 0, DateTimeKind.Utc);
        var (fx, db, svc, owner, tripId) = await SetupAsync(now);
        var (ok, msg, prepared) = await svc.PrepareAsync(owner, tripId, 30, "زحام على الطريق");
        Assert.True(ok, msg);
        Assert.Equal(2, prepared);
        var rows = await svc.ForTripAsync(tripId);
        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, r => r.PassengerName == "ملغاة");
        var first = rows.First(r => r.Seat == 5);
        Assert.Contains("T-DLY", first.Message);
        Assert.Contains("30", first.Message);
        Assert.Contains("5", first.Message);
        Assert.Contains("زحام على الطريق", first.Message);
    }

    [Fact(DisplayName = "التأخر: التحضير لا يُكرَّر لنفس الرحلة ونفس الدقائق")]
    public async Task Prepare_Is_Idempotent()
    {
        var now = new DateTime(2026, 12, 30, 7, 0, 0, DateTimeKind.Utc);
        var (fx, db, svc, owner, tripId) = await SetupAsync(now);
        await svc.PrepareAsync(owner, tripId, 30, null);
        var (ok2, _, second) = await svc.PrepareAsync(owner, tripId, 30, null);
        Assert.True(ok2);
        Assert.Equal(0, second);
        Assert.Equal(2, (await svc.ForTripAsync(tripId)).Count);
        // مدة مختلفة = إشعار جديد (تأخر زاد)
        var (ok3, _, third) = await svc.PrepareAsync(owner, tripId, 45, null);
        Assert.True(ok3);
        Assert.Equal(2, third);
    }

    [Fact(DisplayName = "التأخر: تسجيل الإبلاغ مرة واحدة فقط ويُحفظ اسم من أبلغ")]
    public async Task Mark_Notified_Once()
    {
        var now = new DateTime(2026, 12, 30, 7, 0, 0, DateTimeKind.Utc);
        var (fx, db, svc, owner, tripId) = await SetupAsync(now);
        await svc.PrepareAsync(owner, tripId, 30, null);
        var row = (await svc.ForTripAsync(tripId)).First();
        var (ok, _) = await svc.MarkNotifiedAsync(owner, row.Id);
        Assert.True(ok);
        var again = await svc.MarkNotifiedAsync(owner, row.Id);
        Assert.False(again.Ok);
        var after = (await svc.ForTripAsync(tripId)).First(r => r.Id == row.Id);
        Assert.NotNull(after.NotifiedAtUtc);
        Assert.Equal("own", after.NotifiedByName);
    }

    [Fact(DisplayName = "التأخر: تسجيل تأخر الرحلة في تنبيهات الحافلة يُحضِّر إشعارات الركاب آليًا")]
    public async Task Raising_Delay_Prepares_Passenger_Notices()
    {
        var now = new DateTime(2026, 12, 30, 7, 0, 0, DateTimeKind.Utc);
        var (fx, db, svc, owner, tripId) = await SetupAsync(now);
        var notices = new TripNoticeService(db, fx.Clock, new AuditService(db, fx.Clock));
        var (ok, msg) = await notices.RaiseAsync(owner, tripId, "delayed", 25, "طريق مغلق");
        Assert.True(ok, msg);
        var rows = await svc.ForTripAsync(tripId);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Contains("25", r.Message));
    }
}
