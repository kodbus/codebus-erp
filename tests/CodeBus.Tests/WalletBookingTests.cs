using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>الدفع من رصيد المحفظة عند الحجز: لا يزيد على المتاح، ويُخصم فعلًا مع التذكرة، ويُسجَّل في السجل.</summary>
public class WalletBookingTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc); }

    private static async Task<(CodeBusDbContext db, BookingService bookings, WalletService wallets, Actor actor, int tripId)> Setup(Clock clock)
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-wbook-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        var audit = new AuditService(db, clock);
        var office = new Office { Code = "OF", Name = "مكتب", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var user = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user); await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-W", LineName = "خط", DepartureAtUtc = clock.UtcNow.AddHours(6), OfficeId = office.Id,
            SeatCapacity = 40, TicketPrice = 200m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);
        return (db, new BookingService(db, clock, audit), new WalletService(db, audit, clock), actor, trip.Id);
    }

    [Fact]
    public async Task Paying_from_wallet_debits_the_balance_and_marks_the_ticket_paid()
    {
        var clock = new Clock();
        var (db, bookings, wallets, actor, tripId) = await Setup(clock);
        using var _ = db;
        await wallets.TopUpAsync(actor, "01012345678", "راكب", 500m, WalletMethod.Cash, null, null);
        var wallet = await wallets.FindAsync("01012345678");

        var sale = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = tripId, SeatNumber = 1, PassengerName = "راكب", PassengerPhone = "01012345678",
            PaidFromWallet = 200m, PaidAmount = 0m
        }, actor);

        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal(300m, await wallets.BalanceAsync(wallet!.Id));
        var history = await wallets.HistoryAsync(wallet.Id);
        Assert.Contains(history, h => h.Direction == WalletDirection.Debit && h.TicketId == sale.Value!.Id);
    }

    [Fact]
    public async Task Wallet_shortfall_blocks_the_sale_before_any_write()
    {
        var clock = new Clock();
        var (db, bookings, wallets, actor, tripId) = await Setup(clock);
        using var _ = db;
        await wallets.TopUpAsync(actor, "01099999999", "راكب", 50m, WalletMethod.Cash, null, null);

        var sale = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = tripId, SeatNumber = 2, PassengerName = "راكب", PassengerPhone = "01099999999", PaidFromWallet = 200m
        }, actor);

        Assert.False(sale.Succeeded);
        Assert.Equal("wallet_insufficient", sale.Code);
        Assert.Empty(await db.Tickets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Wallet_debit_posts_a_balanced_journal_entry_and_marks_the_ticket_wallet_balance()
    {
        var clock = new Clock();
        var (db, bookings, wallets, actor, tripId) = await Setup(clock);
        using var _ = db;
        await wallets.TopUpAsync(actor, "01055555555", "راكب", 400m, WalletMethod.Cash, null, null);

        var sale = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = tripId, SeatNumber = 3, PassengerName = "راكب", PassengerPhone = "01055555555", PaidFromWallet = 200m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal("wallet_balance", sale.Value!.PayMethod);

        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.SourceType == "wallet");
        Assert.NotNull(entry);
        Assert.Equal(200m, entry!.Lines.Sum(l => l.Debit));
        Assert.Equal(200m, entry.Lines.Sum(l => l.Credit));
        Assert.Contains(entry.Lines, l => l.AccountCode == "2060" && l.Debit == 200m);
        Assert.Contains(entry.Lines, l => l.AccountCode == "4010" && l.Credit == 200m);
    }
}
