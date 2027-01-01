using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class DeferredRevenueTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data source=/tmp/codebus-defrev-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static TreasuryTransaction Sale(decimal amount) => new()
    {
        Amount = amount,
        Direction = LedgerDirection.In,
        Category = "بيع تذاكر",
        OccurredAtUtc = new DateTime(2026, 12, 25, 7, 0, 0, DateTimeKind.Utc),
        Description = "بيع تذكرة"
    };

    [Fact]
    public async Task Disabled_by_default_sale_still_credits_4010_and_no_2030_account()
    {
        using var db = Db();
        var svc = new DeferredRevenueService(db, new SettingsService(db), new Clock());
        Assert.False(await svc.EnabledAsync());
        var (dr, cr, _) = await TreasuryPostingService.MapAsync(db, Sale(500m));
        Assert.Equal("4010", cr);
        Assert.False(await db.Accounts.AnyAsync(a => a.Code == "2030"));
    }

    [Fact]
    public async Task Enabled_sale_credits_2030_and_creates_the_account()
    {
        using var db = Db();
        var svc = new DeferredRevenueService(db, new SettingsService(db), new Clock());
        await svc.SetEnabledAsync(true);
        Assert.True(await db.Accounts.AnyAsync(a => a.Code == "2030" && a.Type == "liab"));
        var (dr, cr, _) = await TreasuryPostingService.MapAsync(db, Sale(500m));
        Assert.Equal("2030", cr);
    }

    [Fact]
    public async Task Recognition_moves_departed_trip_revenue_to_4010_with_bus_cost_center_and_never_twice()
    {
        using var db = Db();
        var svc = new DeferredRevenueService(db, new SettingsService(db), new Clock());
        await svc.SetEnabledAsync(true);
        var office = new Office { Code = "A", Name = "مكتب اختبار", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-DEP", LineName = "سوهاج - القاهرة", BusNumber = "736",
            DepartureAtUtc = new DateTime(2026, 12, 24, 6, 0, 0, DateTimeKind.Utc),
            OfficeId = office.Id, SeatCapacity = 50, Status = TripStatus.Scheduled, CreatedAtUtc = DateTime.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket { TicketNumber = "D-1", TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب", Price = 300m, PaidAmount = 300m, OfficeId = office.Id, IssuedByUserId = owner.Id, IssuedAtUtc = DateTime.UtcNow, Status = TicketStatus.Issued });
        db.Tickets.Add(new Ticket { TicketNumber = "D-2", TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب٢", Price = 200m, PaidAmount = 200m, OfficeId = office.Id, IssuedByUserId = owner.Id, IssuedAtUtc = DateTime.UtcNow, Status = TicketStatus.Issued });
        await db.SaveChangesAsync();

        var r = await svc.RecognizeDepartedAsync("اختبار");
        Assert.Equal(1, r.Entries);
        Assert.Equal(500m, r.Total);

        var entry = await db.JournalEntries.Include(e => e.Lines).SingleAsync(e => e.SourceType == DeferredRevenueService.SourceType);
        Assert.Equal("736", entry.CostCenter);
        Assert.Equal(500m, entry.Lines.Where(l => l.AccountCode == "2030").Sum(l => l.Debit));
        Assert.Equal(500m, entry.Lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));

        var again = await svc.RecognizeDepartedAsync("اختبار");
        Assert.Equal(0, again.Entries);
        Assert.Equal(1, await db.JournalEntries.CountAsync(e => e.SourceType == DeferredRevenueService.SourceType));
    }

    [Fact]
    public async Task Recognition_does_nothing_while_disabled()
    {
        using var db = Db();
        var svc = new DeferredRevenueService(db, new SettingsService(db), new Clock());
        var r = await svc.RecognizeDepartedAsync("اختبار");
        Assert.Equal(0, r.Entries);
        Assert.Equal(0, await db.JournalEntries.CountAsync());
    }
}
