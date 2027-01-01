using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// إعلان المحطة التالية: المحطة القادمة بموعدها، وركابها بأسمائهم وأرقام مقاعدهم،
/// والتنبيه يستحق قبلها بعشر دقائق، ومن بلا محطة مسجّلة يظهر في قائمة مستقلة ولا يُخفى.
/// </summary>
public class NextStationTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, NextStationService svc, Actor owner, int tripId, int stationId)> SetupAsync(DateTime now)
    {
        var fx = new TestDb(now);
        var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = now.Date };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now.Date };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var st = new Station { Name = "طهطا", Governorate = "سوهاج", OfficeId = office.Id, IsActive = true };
        var st2 = new Station { Name = "المراغة", Governorate = "سوهاج", OfficeId = office.Id, IsActive = true };
        db.Stations.AddRange(st, st2); await db.SaveChangesAsync();
        var dep = Fmt.FromCairo(Fmt.ToCairo(now).Date.AddHours(9));
        var trip = new Trip
        {
            Code = "T-NS", LineName = "طهطا - أسيوط", OriginCity = "سوهاج", DestinationCity = "أسيوط",
            BusNumber = "7", SeatCapacity = 40, TicketPrice = 100m, Status = TripStatus.Scheduled,
            OfficeId = office.Id, DepartureAtUtc = dep, ArrivalAtUtc = dep.AddHours(3),
            CreatedAtUtc = now, CreatedByUserId = owner.Id,
            IntermediateStationsJson = "طهطا|10:30;المراغة|11:15"
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        db.Tickets.AddRange(
            new Ticket { TicketNumber = "T-1", TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب طهطا", PassengerPhone = "01000000005", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, IssuedAtUtc = now, IssuedByUserId = owner.Id, OfficeId = office.Id, AlightStationId = st.Id },
            new Ticket { TicketNumber = "T-2", TripId = trip.Id, SeatNumber = 9, PassengerName = "راكب بلا محطة", PassengerPhone = "01000000009", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, IssuedAtUtc = now, IssuedByUserId = owner.Id, OfficeId = office.Id });
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "own", Role.Owner, "اختبار");
        return (fx, db, new NextStationService(db, fx.Clock), actor, trip.Id, st.Id);
    }

    [Fact(DisplayName = "إعلان المحطة: قبل المحطة بعشر دقائق يكون التنبيه مستحقًا، وركاب المحطة يظهرون بمقاعدهم")]
    public async Task Alert_Due_Ten_Minutes_Before()
    {
        var day = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        var now = Fmt.FromCairo(Fmt.ToCairo(day).Date.AddHours(10).AddMinutes(20));   // ١٠:٢٠ ⇒ باقٍ ١٠ دقائق على ١٠:٣٠
        var (fx, db, svc, owner, tripId, _) = await SetupAsync(now);
        await using var _fx = fx; await using var _db = db;

        var b = await svc.BoardAsync(owner, tripId);
        Assert.NotNull(b);
        Assert.Equal("طهطا", b!.Next!.Name);
        Assert.Equal(10, b.MinutesToNext);
        Assert.True(b.AlertDue);
        var p = Assert.Single(b.Alighting);
        Assert.Equal("راكب طهطا", p.Name);
        Assert.Equal(5, p.Seat);
        Assert.Equal("01000000005", p.Phone);
        // من بلا محطة مسجّلة يظهر في قائمة مستقلة.
        Assert.Single(b.NoStation);
        Assert.Equal(9, b.NoStation[0].Seat);
    }

    [Fact(DisplayName = "إعلان المحطة: قبلها بأربعين دقيقة لا تنبيه، والمحطات تظهر بترتيبها ومواعيدها")]
    public async Task No_Alert_Too_Early()
    {
        var day = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        var now = Fmt.FromCairo(Fmt.ToCairo(day).Date.AddHours(9).AddMinutes(50));   // ٠٩:٥٠ ⇒ باقٍ ٤٠ دقيقة
        var (fx, db, svc, owner, tripId, _) = await SetupAsync(now);
        await using var _fx = fx; await using var _db = db;

        var b = await svc.BoardAsync(owner, tripId);
        Assert.NotNull(b);
        Assert.Equal(40, b!.MinutesToNext);
        Assert.False(b.AlertDue);
        Assert.Equal(4, b.Stations.Count);                       // الانطلاق + محطتان + الوصول
        Assert.Equal("سوهاج", b.Stations[0].Name);
        Assert.True(b.Stations[0].IsOrigin);
        Assert.Equal("أسيوط", b.Stations[^1].Name);
        Assert.True(b.Stations[^1].IsDestination);
    }
}
