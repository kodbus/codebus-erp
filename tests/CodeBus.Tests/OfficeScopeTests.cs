using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حارس نطاق المكاتب: مستخدم بمكتب واحد لا يرى بيانات مكتب آخر في الرحلات والتذاكر والخزينة والشحنات والمخزون،
/// والمالك (بلا نطاق) يرى الكل. الافتراضي بلا نطاق = لا تقييد.
/// </summary>
public class OfficeScopeTests
{
    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-scope-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task SeedAsync(CodeBusDbContext db)
    {
        var a = new Office { Code = "A", Name = "مكتب أ", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        var b = new Office { Code = "B", Name = "مكتب ب", IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Offices.AddRange(a, b); await db.SaveChangesAsync();
        var u = new AppUser { UserName = "u", FullName = "مستخدم", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(u); await db.SaveChangesAsync();

        foreach (var (office, tag) in new[] { (a, "A"), (b, "B") })
        {
            var trip = new Trip { Code = "T-" + tag, LineName = "خط " + tag, DepartureAtUtc = DateTime.UtcNow, OfficeId = office.Id, SeatCapacity = 40, CreatedAtUtc = DateTime.UtcNow };
            db.Trips.Add(trip); await db.SaveChangesAsync();
            db.Tickets.Add(new Ticket { TicketNumber = "K-" + tag, TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب " + tag, Price = 100m, PaidAmount = 100m, OfficeId = office.Id, IssuedByUserId = u.Id, IssuedAtUtc = DateTime.UtcNow, Status = TicketStatus.Issued });
            db.TreasuryTransactions.Add(new TreasuryTransaction { Amount = 100m, Direction = LedgerDirection.In, Category = "بيع تذاكر", OccurredAtUtc = DateTime.UtcNow, OfficeId = office.Id });
            db.Shipments.Add(new Shipment { Code = "S-" + tag, SenderName = "م", ReceiverName = "س", Pieces = 1, Amount = 10m, AtUtc = DateTime.UtcNow, OfficeId = office.Id });
            db.Parts.Add(new Part { Name = "صنف " + tag, Code = "P-" + tag, Quantity = 1, OfficeId = office.Id });
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Default_without_scope_sees_everything()
    {
        using var db = Db();
        await SeedAsync(db);
        Assert.Equal(2, await db.Trips.CountAsync());
        Assert.Equal(2, await db.Tickets.CountAsync());
        Assert.Equal(2, await db.TreasuryTransactions.CountAsync());
        Assert.Equal(2, await db.Shipments.CountAsync());
        Assert.Equal(2, await db.Parts.CountAsync());
    }

    [Fact]
    public async Task Scoped_user_sees_only_his_office_on_every_protected_surface()
    {
        using var db = Db();
        await SeedAsync(db);
        var officeA = await db.Offices.AsNoTracking().Where(o => o.Code == "A").Select(o => o.Id).FirstAsync();

        db.ScopeOfficeIds = new[] { officeA };

        var trips = await db.Trips.ToListAsync();
        Assert.Single(trips);
        Assert.Equal("T-A", trips[0].Code);

        var tickets = await db.Tickets.ToListAsync();
        Assert.Single(tickets);
        Assert.Equal("K-A", tickets[0].TicketNumber);

        Assert.Single(await db.TreasuryTransactions.ToListAsync());
        Assert.Single(await db.Shipments.ToListAsync());
        Assert.Single(await db.Parts.ToListAsync());

        // والمالك (بلا نطاق) يرى الكل — الاختبار العكسي.
        db.ScopeOfficeIds = null;
        Assert.Equal(2, await db.Trips.CountAsync());
    }
}
