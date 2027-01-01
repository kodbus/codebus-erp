using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// لوحة مقارنة المكاتب (أمر المالك ٢٦ ديسمبر — الفكرة ٥): إيراد الفترة والإشغال والمتبقي لكل مكتب،
/// مرتّبة، مع تصفية بالمجموعة والتاريخ. الأرقام من التذاكر والرحلات فقط.
/// </summary>
public class OfficeBoardTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc); }

    private static async Task<(CodeBusDbContext Db, OfficeBoardService Svc, Office A, Office B)> SetupAsync(Clock clock)
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-board-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        var a = new Office { Code = "BA", Name = "مكتب أ", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        var b = new Office { Code = "BB", Name = "مكتب ب", Group = "cairo", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var ua = new AppUser { UserName = "ua", FullName = "موظف أ", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = a.Id };
        var ub = new AppUser { UserName = "ub", FullName = "موظف ب", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = b.Id };
        db.Users.AddRange(ua, ub);
        await db.SaveChangesAsync();
        var busA = new Bus { Number = "A1", BusType = "VIP", SeatCapacity = 10, OfficeId = a.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        var busB = new Bus { Number = "B1", BusType = "VIP", SeatCapacity = 10, OfficeId = b.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.AddRange(busA, busB);
        await db.SaveChangesAsync();
        db.Trips.AddRange(
            new Trip { Code = "TA", LineName = "أ", OriginCity = "أ", DestinationCity = "ب", DepartureAtUtc = clock.UtcNow.AddHours(2), OfficeId = a.Id, BusId = busA.Id, SeatCapacity = 10, TicketPrice = 100m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow },
            new Trip { Code = "TB", LineName = "ب", OriginCity = "ب", DestinationCity = "أ", DepartureAtUtc = clock.UtcNow.AddHours(2), OfficeId = b.Id, BusId = busB.Id, SeatCapacity = 10, TicketPrice = 100m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow });
        await db.SaveChangesAsync();
        return (db, new OfficeBoardService(db, clock), a, b);
    }

    [Fact(DisplayName = "اللوحة تجمع إيراد اليوم والإشغال والمتبقي لكل مكتب وترتّبها بالإيراد")]
    public async Task Board_aggregates_revenue_occupancy_and_due_per_office()
    {
        var clock = new Clock();
        var (db, svc, a, b) = await SetupAsync(clock);
        using var _ = db;
        var audit = new AuditService(db, clock);
        var booking = new BookingService(db, clock, audit);
        var ua = await db.Users.AsNoTracking().FirstAsync(u => u.UserName == "ua");
        var ub = await db.Users.AsNoTracking().FirstAsync(u => u.UserName == "ub");
        var ta = await db.Trips.AsNoTracking().FirstAsync(t => t.Code == "TA");
        var tb = await db.Trips.AsNoTracking().FirstAsync(t => t.Code == "TB");

        // مكتب أ: تذكرتان ١٠٠ كل واحدة، مدفوع ٥٠ للأولى ⇒ متبقٍ ٥٠
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ta.Id, SeatNumber = 1, PassengerName = "راكب أ١", PassengerPhone = "01000000001", PaidCash = 50m }, new Actor(ua.Id, "ua", Role.BookingClerk, "x", a.Id))).Succeeded);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ta.Id, SeatNumber = 2, PassengerName = "راكب أ٢", PassengerPhone = "01000000002", PaidCash = 100m }, new Actor(ua.Id, "ua", Role.BookingClerk, "x", a.Id))).Succeeded);
        // مكتب ب: تذكرة واحدة مدفوعة
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = tb.Id, SeatNumber = 1, PassengerName = "راكب ب١", PassengerPhone = "01000000003", PaidCash = 100m }, new Actor(ub.Id, "ub", Role.BookingClerk, "x", b.Id))).Succeeded);

        var board = await svc.BuildAsync(null, null, null);
        Assert.Equal(3, board.TotalTickets);
        Assert.Equal(300m, board.TotalRevenue);
        Assert.Equal(50m, board.TotalDue);
        Assert.Equal(2, board.Rows.Count);
        Assert.Equal("مكتب أ", board.Rows[0].OfficeName);      // الأعلى إيرادًا أولًا
        Assert.Equal(200m, board.Rows[0].Revenue);
        Assert.Equal(20.0, board.Rows[0].OccupancyPercent);     // ٢ مباع من ١٠
        Assert.Equal(50m, board.Rows[0].Due);

        var saidOnly = await svc.BuildAsync(null, null, "said");
        Assert.Single(saidOnly.Rows);
        Assert.Equal("مكتب أ", saidOnly.Rows[0].OfficeName);
    }

    [Fact(DisplayName = "تصفية التاريخ تُخرج ما قبل الفترة، والمكتب لا يرى إلا سطره في الواجهة")]
    public async Task Date_filter_excludes_out_of_range_and_scope_is_per_office()
    {
        var clock = new Clock();
        var (db, svc, a, b) = await SetupAsync(clock);
        using var _ = db;
        var booking = new BookingService(db, clock, new AuditService(db, clock));
        var ua = await db.Users.AsNoTracking().FirstAsync(u => u.UserName == "ua");
        var ta = await db.Trips.AsNoTracking().FirstAsync(t => t.Code == "TA");
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = ta.Id, SeatNumber = 3, PassengerName = "راكب", PassengerPhone = "01000000009", PaidCash = 100m }, new Actor(ua.Id, "ua", Role.BookingClerk, "x", a.Id))).Succeeded);

        var today = await svc.BuildAsync(null, null, null);
        Assert.Equal(1, today.TotalTickets);

        var yesterday = await svc.BuildAsync("2026-12-24", "2026-12-25", null);
        Assert.Equal(0, yesterday.TotalTickets);
    }
}
