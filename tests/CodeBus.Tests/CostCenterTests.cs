using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// مراكز التكلفة (طلب المالك ٢٤ ديسمبر): كل قيد مرتبط برحلة يحمل حافلتها وخطها،
/// فيُقرأ ربح كل حافلة وكل خط من القيود نفسها.
/// </summary>
public class CostCenterTests
{
    [Fact(DisplayName = "قيد بيع تذكرة يحمل مركز التكلفة (حافلة · خط) ويظهر في تقرير المراكز")]
    public async Task Ticket_Entry_Carries_CostCenter_And_Reports()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 13, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CC", Name = "مكتب المراكز", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerCC", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerCC", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-CC9", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000099", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 7, PassengerName = "راكب مراكز", PassengerPhone = "01000000061",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType);
        Assert.Contains("B-CC9", entry.CostCenter);
        Assert.Contains("طهطا", entry.CostCenter);

        var svc = new FinancialStatementsService(db, fx.Clock);
        var rows = await svc.CostCentersAsync("2026-12-01", "2027-01-01");
        Assert.Single(rows);
        Assert.Equal(400m, rows[0].Revenue);
        Assert.Equal(400m, rows[0].Net);
        Assert.Equal(400m, rows[0].Cash);
    }

    [Fact(DisplayName = "قيد قديم بلا مركز تكلفة: يُستدل على حافلته وخطه من حركة الخزينة المرتبطة")]
    public async Task Old_Entry_Without_CostCenter_Is_Derived_From_Movement()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 13, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "CX", Name = "مكتب قديم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerCX", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var trip = new Trip { Code = "CX-1", LineName = "سوهاج ← القاهرة", OriginCity = "سوهاج", DestinationCity = "القاهرة", BusNumber = "B-CX7", DepartureAtUtc = fx.Clock.UtcNow, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id, CreatedByUserId = owner.Id };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var move = new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 300m, Category = "بيع تذكرة", Description = "تذكرة قديمة", TripId = trip.Id, UserId = owner.Id, ReferenceNumber = "T-OLD-1", OfficeId = office.Id };
        db.TreasuryTransactions.Add(move);
        await db.SaveChangesAsync();
        // القيد أُنشئ تلقائيًا، ثم صُفِّر مركزه ليحاكي قيدًا سابقًا لوجود العمود.
        var posted = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType);
        Assert.NotNull(posted.CostCenter);
        await db.Database.ExecuteSqlRawAsync($"UPDATE \"JournalEntries\" SET \"CostCenter\" = NULL WHERE \"Id\" = {posted.Id};");

        var svc = new FinancialStatementsService(db, fx.Clock);
        var rows = await svc.CostCentersAsync("2026-12-01", "2027-01-01");
        Assert.Single(rows);
        Assert.Contains("B-CX7", rows[0].Center);
        Assert.Equal(300m, rows[0].Revenue);
    }
}
