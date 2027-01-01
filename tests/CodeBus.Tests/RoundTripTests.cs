using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ١٨ (أمر المالك ٢٦ ديسمبر): حجز الذهاب والعودة معًا في خطوة واحدة —
/// مقعدان وسعران في نفس الشاشة، تذكرة لكل رحلة، والاثنتان في مجموعة واحدة.
/// </summary>
public class RoundTripTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-roundtrip-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<(CodeBusDbContext Db, BookingService Bookings, Actor Clerk, Trip Out, Trip Ret)>
        SetupAsync(Clock clock, decimal outPrice = 300m, decimal retPrice = 200m)
    {
        var db = Db();
        var audit = new AuditService(db, clock);
        var bookings = new BookingService(db, clock, audit);
        var office = new Office { Code = "OF", Name = "مكتب", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var clerkUser = new AppUser
        {
            UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk,
            IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = office.Id
        };
        db.Users.Add(clerkUser); await db.SaveChangesAsync();
        var clerk = new Actor(clerkUser.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);

        var go = new Trip
        {
            Code = "T-GO", LineName = "طهطا - رمسيس",
            DepartureAtUtc = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc),
            OfficeId = office.Id, SeatCapacity = 40, TicketPrice = outPrice, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        var back = new Trip
        {
            Code = "T-BACK", LineName = "رمسيس - طهطا",
            DepartureAtUtc = new DateTime(2026, 12, 29, 15, 0, 0, DateTimeKind.Utc),
            OfficeId = office.Id, SeatCapacity = 40, TicketPrice = retPrice, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.AddRange(go, back); await db.SaveChangesAsync();
        return (db, bookings, clerk, go, back);
    }

    [Fact(DisplayName = "ذهاب وعودة: تذكرتان في مجموعة واحدة، مقعدان، والسعر والمدفوع مجموع الرحلتين")]
    public async Task Round_trip_books_two_tickets_in_one_group()
    {
        var clock = new Clock();
        var (db, bookings, clerk, go, back) = await SetupAsync(clock);
        using var _ = db;

        var res = await bookings.BookRoundTripAsync(new RoundTripRequest
        {
            Out = new BookSeatRequest { TripId = go.Id, SeatNumber = 5, PassengerName = "راكب مزدوج", PassengerPhone = "01000000009", PaidCash = 500m },
            Return = new BookSeatRequest { TripId = back.Id, SeatNumber = 7 }
        }, clerk);

        Assert.True(res.Succeeded, res.Error);
        var r = res.Value!;
        Assert.Equal(go.Id, r.OutTicket.TripId);
        Assert.Equal(back.Id, r.ReturnTicket.TripId);
        Assert.Equal(5, r.OutTicket.SeatNumber);
        Assert.Equal(7, r.ReturnTicket.SeatNumber);
        Assert.Equal(r.OutTicket.Group, r.ReturnTicket.Group);
        Assert.StartsWith("R", r.OutTicket.Group);
        // الربط كله بالمجموعة وحدها — بلا أي عمود جديد في قاعدة المالك.
        Assert.Equal(2, await db.Tickets.CountAsync(t => t.Group == r.Group));
        Assert.Equal(500m, r.TotalPrice);
        // المدفوع ٥٠٠ موزّع بنسبة السعرين (٣٠٠ / ٢٠٠).
        Assert.Equal(300m, r.OutTicket.PaidAmount);
        Assert.Equal(200m, r.ReturnTicket.PaidAmount);
        Assert.Equal(500m, r.TotalPaid);

        // المقعدان محجوزان فعلًا في الرحلتين.
        Assert.True(await db.SeatAllocations.AnyAsync(a => a.TripId == go.Id && a.SeatNumber == 5));
        Assert.True(await db.SeatAllocations.AnyAsync(a => a.TripId == back.Id && a.SeatNumber == 7));
    }

    [Fact(DisplayName = "عودة قبل الذهاب تُرفض ولا تُصدر أي تذكرة")]
    public async Task Return_before_outbound_is_rejected()
    {
        var clock = new Clock();
        var (db, bookings, clerk, go, back) = await SetupAsync(clock);
        using var _ = db;
        back.DepartureAtUtc = go.DepartureAtUtc.AddHours(-2);
        await db.SaveChangesAsync();

        var res = await bookings.BookRoundTripAsync(new RoundTripRequest
        {
            Out = new BookSeatRequest { TripId = go.Id, SeatNumber = 3, PassengerName = "راكب مزدوج", PaidCash = 100m },
            Return = new BookSeatRequest { TripId = back.Id, SeatNumber = 4 }
        }, clerk);

        Assert.False(res.Succeeded);
        Assert.Equal("return_before_out", res.Code);
        Assert.Equal(0, await db.Tickets.CountAsync());
    }

    [Fact(DisplayName = "مقعد العودة محجوز ⇒ يُلغى الذهاب تلقائيًا فلا يبقى حجز ناقص")]
    public async Task Taken_return_seat_rolls_back_the_outbound_ticket()
    {
        var clock = new Clock();
        var (db, bookings, clerk, go, back) = await SetupAsync(clock);
        using var _ = db;

        // مقعد ٩ في رحلة العودة محجوز لراكب آخر.
        var other = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = back.Id, SeatNumber = 9, PassengerName = "راكب آخر", PaidCash = 200m
        }, clerk);
        Assert.True(other.Succeeded, other.Error);

        var res = await bookings.BookRoundTripAsync(new RoundTripRequest
        {
            Out = new BookSeatRequest { TripId = go.Id, SeatNumber = 2, PassengerName = "راكب مزدوج", PaidCash = 500m },
            Return = new BookSeatRequest { TripId = back.Id, SeatNumber = 9 }
        }, clerk);

        Assert.False(res.Succeeded);
        var live = await db.Tickets.Where(t => t.Status == TicketStatus.Issued).ToListAsync();
        Assert.Single(live);                                   // تذكرة الراكب الآخر وحدها
        Assert.Equal("راكب آخر", live[0].PassengerName);
        Assert.False(await db.SeatAllocations.AnyAsync(a => a.TripId == go.Id && a.SeatNumber == 2));
    }
}
