using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل عطب الخزينة (أمر main ٢٨ ديسمبر): ردّ إلغاء التذكرة يُقيَّد على **خزينة مكتب حركة القبض الأصلية**،
/// لا على خزينة أخرى. هذا هو العطب الذي أنتج −740 على خزينة جهينة لبيع وقع في مكتبين آخرين (22/12).
/// </summary>
public class RefundCashboxLockTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Trip trip, Office office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "RC", Name = "مكتب الردّ", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerRC", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRC", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-RC", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000003", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-29", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip, office);
    }

    [Fact(DisplayName = "الردّ يُقيَّد على خزينة مكتب حركة القبض نفسها، لا على خزينة أخرى")]
    public async Task Refund_Posts_To_The_Collecting_Office_Cashbox()
    {
        var (fx, db, actor, trip, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));

        var sale = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب الردّ", PassengerPhone = "01000000061", PaidCash = 370m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        var cancel = await booking.CancelBookingAsync(sale.Value!.Id, "طلب الراكب", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        // حركة القبض: مكتب القبض
        var collect = await db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == sale.Value.Id && m.Direction == LedgerDirection.In).ToListAsync();
        Assert.Single(collect);
        var collectingOffice = collect[0].OfficeId;

        // الردّ: نفس مكتب القبض
        var refund = await db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == sale.Value.Id && m.Direction == LedgerDirection.Out).ToListAsync();
        Assert.NotEmpty(refund);
        Assert.All(refund, r => Assert.Equal(collectingOffice, r.OfficeId));

        // والقيد المحاسبي: سطر الخزينة في الردّ هو نفسه سطر الخزينة في البيع
        var ticketNo = sale.Value.TicketNumber;
        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .Where(e => e.Memo.Contains(ticketNo)).OrderBy(e => e.Id).ToListAsync();
        var saleEntry = entries.FirstOrDefault(e => e.Lines.Any(l => l.AccountCode.StartsWith("1010") && l.Debit > 0));
        var refundEntry = entries.FirstOrDefault(e => e.Lines.Any(l => l.AccountCode.StartsWith("1010") && l.Credit > 0));
        Assert.NotNull(saleEntry);
        Assert.NotNull(refundEntry);
        var saleCash = saleEntry!.Lines.FirstOrDefault(l => l.AccountCode.StartsWith("1010"));
        var refundCash = refundEntry!.Lines.FirstOrDefault(l => l.AccountCode.StartsWith("1010"));
        Assert.NotNull(saleCash);
        Assert.NotNull(refundCash);
        Assert.Equal(saleCash!.AccountCode, refundCash!.AccountCode);
        Assert.Equal(370m, refundCash.Credit);
    }
}
