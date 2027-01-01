using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class BoardingTests
{
    private sealed class Clock : IAppClock { public DateTime UtcNow => new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc); }

    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-board-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<(int ticketId, string number)> SeedAsync(CodeBusDbContext db, TicketStatus status = TicketStatus.Issued)
    {
        var office = new Office { Code = "A", Name = "مكتب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var user = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(user); await db.SaveChangesAsync();
        var trip = new Trip { Code = "T-B1", LineName = "سوهاج - القاهرة", DepartureAtUtc = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc), OfficeId = office.Id, SeatCapacity = 50, CreatedAtUtc = DateTime.UtcNow };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var t = new Ticket { TicketNumber = "TKT-1001", TripId = trip.Id, SeatNumber = 7, PassengerName = "راكب الصعود", Price = 300m, PaidAmount = 300m, OfficeId = office.Id, IssuedByUserId = user.Id, IssuedAtUtc = DateTime.UtcNow, Status = status };
        db.Tickets.Add(t); await db.SaveChangesAsync();
        return (t.Id, t.TicketNumber);
    }

    [Fact]
    public async Task Scan_finds_the_ticket_and_boarding_is_recorded_once()
    {
        using var db = Db();
        var (id, number) = await SeedAsync(db);
        var svc = new BoardingService(db, new Clock());

        var found = await svc.FindAsync(number);
        Assert.NotNull(found);
        Assert.Equal("راكب الصعود", found!.Passenger);
        Assert.Equal(7, found.SeatNumber);
        Assert.False(found.Boarded);

        var first = await svc.BoardAsync(id, "مشرف");
        Assert.True(first.Ok);
        var again = await svc.BoardAsync(id, "مشرف");
        Assert.False(again.Ok);
        Assert.Contains("سبق", again.Message);

        var after = await svc.FindAsync(number);
        Assert.True(after!.Boarded);
        Assert.Equal("مشرف", after.BoardedBy);
    }

    [Fact]
    public async Task Cancelled_ticket_cannot_board()
    {
        using var db = Db();
        var (id, _) = await SeedAsync(db, TicketStatus.Cancelled);
        var svc = new BoardingService(db, new Clock());
        var r = await svc.BoardAsync(id, "مشرف");
        Assert.False(r.Ok);
        Assert.Contains("ملغاة", r.Message);
    }

    [Fact]
    public async Task Undo_requires_reason_and_keeps_the_ticket()
    {
        using var db = Db();
        var (id, _) = await SeedAsync(db);
        var svc = new BoardingService(db, new Clock());
        await svc.BoardAsync(id, "مشرف");

        var noReason = await svc.UndoAsync(id, "  ", "مشرف");
        Assert.False(noReason.Ok);

        var undone = await svc.UndoAsync(id, "راكب آخر", "مشرف");
        Assert.True(undone.Ok);
        var t = await db.Tickets.SingleAsync();
        Assert.NotNull(t.BoardUndoneAtUtc);
        Assert.Contains("راكب آخر", t.BoardUndoneReason!);
        Assert.Equal(1, await db.Tickets.CountAsync());
    }
}
