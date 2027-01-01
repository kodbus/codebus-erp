using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// ترتيب الخطوط بالأرباح (أمر المالك ٢٥ ديسمبر): الإيراد = المدفوع على التذاكر الصادرة فقط،
/// المصروفات = حركات الخزينة «صادر» المربوطة برحلات الخط، والترتيب من الأعلى ربحًا للأقل.
/// </summary>
public class LineProfitTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, int UserId);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "LP", Name = "مكتب أرباح", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "lpOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return new Fx(fx, db, office, user.Id);
    }

    private static async Task<Trip> AddTripAsync(Fx f, string line, string date, string time)
    {
        var departure = DateTime.SpecifyKind(DateTime.Parse($"{date}T{time}:00"), DateTimeKind.Utc);
        var trip = new Trip
        {
            Code = "R-LP-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            LineName = line, OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = departure, ArrivalAtUtc = departure.AddHours(3),
            BusNumber = "LP1", SeatCapacity = 40, TicketPrice = 400m,
            Status = TripStatus.Scheduled, OfficeId = f.Office.Id, CreatedAtUtc = f.Db.Clock.UtcNow
        };
        f.Ctx.Trips.Add(trip);
        await f.Ctx.SaveChangesAsync();
        return trip;
    }

    private static void AddTicket(Fx f, Trip trip, decimal paid, TicketStatus status, int seat)
        => f.Ctx.Tickets.Add(new Ticket
        {
            TicketNumber = "T-LP-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            TripId = trip.Id, SeatNumber = seat, PassengerName = "راكب", Price = paid, PaidAmount = paid,
            OfficeId = f.Office.Id, IssuedByUserId = f.UserId, IssuedAtUtc = f.Db.Clock.UtcNow, Status = status
        });

    private static void AddExpense(Fx f, Trip trip, decimal amount)
        => f.Ctx.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = f.Db.Clock.UtcNow, Direction = LedgerDirection.Out, Amount = amount, Method = "cash",
            Category = "وقود", Description = "مصروف رحلة", TripId = trip.Id, UserId = f.UserId, OfficeId = f.Office.Id
        });

    [Fact(DisplayName = "الترتيب بالربح: الخط الأعلى ربحًا أولًا، والإيراد من الصادر فقط")]
    public async Task Ranks_By_Profit()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var a1 = await AddTripAsync(f, "طهطا ← رمسيس", "2026-12-20", "20:00");
        AddTicket(f, a1, 400m, TicketStatus.Issued, 1);
        AddTicket(f, a1, 400m, TicketStatus.Issued, 2);
        AddTicket(f, a1, 400m, TicketStatus.Cancelled, 3);   // ملغاة: لا تُحسب
        AddExpense(f, a1, 200m);

        var b1 = await AddTripAsync(f, "المرج ← جهينة", "2026-12-21", "07:00");
        AddTicket(f, b1, 300m, TicketStatus.Issued, 1);

        await f.Ctx.SaveChangesAsync();

        var rows = await new LineProfitService(f.Ctx).BuildAsync(
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), f.Office.Id);

        Assert.Equal(2, rows.Count);
        Assert.Equal("طهطا ← رمسيس", rows[0].LineName);
        Assert.Equal(800m, rows[0].Revenue);
        Assert.Equal(200m, rows[0].Expenses);
        Assert.Equal(600m, rows[0].Profit);
        Assert.Equal(2, rows[0].Tickets);

        Assert.Equal("المرج ← جهينة", rows[1].LineName);
        Assert.Equal(300m, rows[1].Revenue);
        Assert.Equal(0m, rows[1].Expenses);   // لا مصروف مسجّل ⇒ صفر ولا يُخترع
        Assert.Equal(300m, rows[1].Profit);
    }

    [Fact(DisplayName = "الخط الذي مصروفه أكبر من إيراده يظهر بخسارة وترتيبه الأخير")]
    public async Task Loss_Line_Ranks_Last()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var win = await AddTripAsync(f, "خط رابح", "2026-12-20", "20:00");
        AddTicket(f, win, 500m, TicketStatus.Issued, 1);

        var loss = await AddTripAsync(f, "خط خاسر", "2026-12-21", "20:00");
        AddTicket(f, loss, 100m, TicketStatus.Issued, 1);
        AddExpense(f, loss, 350m);

        await f.Ctx.SaveChangesAsync();

        var rows = await new LineProfitService(f.Ctx).BuildAsync(
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), f.Office.Id);

        Assert.Equal("خط رابح", rows[0].LineName);
        Assert.Equal(-250m, rows[1].Profit);
    }

    [Fact(DisplayName = "الرحلات خارج الفترة لا تدخل التقرير")]
    public async Task Outside_Period_Excluded()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var old = await AddTripAsync(f, "خط قديم", "2026-11-10", "20:00");
        AddTicket(f, old, 400m, TicketStatus.Issued, 1);
        await f.Ctx.SaveChangesAsync();

        var rows = await new LineProfitService(f.Ctx).BuildAsync(
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), f.Office.Id);

        Assert.Empty(rows);
    }
}
