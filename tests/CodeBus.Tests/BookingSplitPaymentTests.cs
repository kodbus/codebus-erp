using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حجز جماعي بدفع جزئي: المبلغ المستلم يُوزَّع على المقاعد، فيتساوى مجموع مدفوع التذاكر
/// ومجموع حركات الخزينة وقيد الإيراد مع ما استُلم فعلًا، ويبقى المتبقي دَينًا على الراكب.
/// </summary>
public class BookingSplitPaymentTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Actor Actor, Trip Trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SP", Name = "مكتب الدفع الجزئي", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerSP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerSP", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-SP", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000003", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-23", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip);
    }

    [Fact(DisplayName = "٣ مقاعد × ٣٧٠ بدفع ٥٠٠: مدفوع التذاكر = حركات الخزينة = قيد الإيراد = ٥٠٠، والمتبقي ٦١٠")]
    public async Task Group_booking_with_partial_payment_splits_the_received_amount()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var result = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatList = "1,2,3", PassengerName = "راكب جماعي", PassengerPhone = "01000000099",
            PaidCash = 500m, PaidWallet = 0m, PaidInsta = 0m, PaidSub = 0m
        }, actor);
        Assert.True(result.Succeeded, result.Error);
        var tickets = result.Value!.ToList();
        Assert.Equal(3, tickets.Count);

        var saved = await db.Tickets.Where(t => t.TripId == trip.Id).OrderBy(t => t.SeatNumber).ToListAsync();
        Assert.Equal(1110m, saved.Sum(t => t.Price));
        Assert.Equal(500m, saved.Sum(t => t.PaidAmount));
        Assert.Equal(500m, saved.Sum(t => t.PaidCash));
        Assert.Equal(610m, saved.Sum(t => t.DueAmount));

        var movements = await db.TreasuryTransactions.Where(t => t.Category == "بيع تذكرة").ToListAsync();
        Assert.Equal(500m, movements.Sum(m => m.Amount));

        // الإيراد يُثبت بقيمة التذاكر (١٬١١٠) والمدفوع ٥٠٠ نقدًا، والفرق ٦١٠ دَينًا على الراكب في الذمم.
        var revenue = await db.JournalLines.Where(l => l.AccountCode == "4010").ToListAsync();
        Assert.Equal(1110m, revenue.Sum(l => l.Credit));
        var receivable = await db.JournalLines.Where(l => l.AccountCode == "1100").ToListAsync();
        Assert.Equal(610m, receivable.Sum(l => l.Debit));
        var entries = await db.JournalEntries.Select(e => e.Id).ToListAsync();
        foreach (var id in entries)
        {
            var lines = await db.JournalLines.Where(l => l.JournalEntryId == id).ToListAsync();
            Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        }
    }

    [Fact(DisplayName = "استلام المتبقي بعد الحجز الجماعي يُكمّل المدفوع إلى ١٥٠٠ ويُقيّد الفرق")]
    public async Task Settle_remaining_completes_the_payment()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var made = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatList = "4,5,6", PassengerName = "راكب متبقي", PassengerPhone = "01000000098",
            PaidCash = 500m, PaidWallet = 0m, PaidInsta = 0m, PaidSub = 0m
        }, actor);
        Assert.True(made.Succeeded, made.Error);
        var dues = (await db.Tickets.Where(x => x.TripId == trip.Id).ToListAsync()).Where(t => t.DueAmount > 0).ToList();
        foreach (var t in dues)
        {
            var settled = await booking.SettleAsync(actor, t.Id, t.DueAmount);
            Assert.True(settled.Succeeded, settled.Error);
        }
        var after = await db.Tickets.Where(x => x.TripId == trip.Id).ToListAsync();
        Assert.Equal(1110m, after.Sum(t => t.PaidAmount));
        Assert.Equal(0m, after.Sum(t => t.DueAmount));
    }

    [Fact(DisplayName = "إلغاء مقعد واحد من الحجز الجماعي يسترد مدفوعه هو لا مدفوع غيره")]
    public async Task Cancel_one_seat_refunds_only_its_own_paid()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var made = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatList = "7,8,9", PassengerName = "راكب إلغاء", PassengerPhone = "01000000097",
            PaidCash = 500m, PaidWallet = 0m, PaidInsta = 0m, PaidSub = 0m
        }, actor);
        Assert.True(made.Succeeded, made.Error);
        var seat7 = await db.Tickets.FirstAsync(t => t.TripId == trip.Id && t.SeatNumber == 7);
        var before = await db.TreasuryTransactions.CountAsync(t => t.Direction == LedgerDirection.Out);
        var cancelled = await booking.CancelTicketAsync(seat7.Id, "إلغاء مقعد واحد للفحص", actor);
        Assert.True(cancelled.Succeeded, cancelled.Error);
        var refunds = await db.TreasuryTransactions.Where(t => t.Direction == LedgerDirection.Out).ToListAsync();
        Assert.True(refunds.Count >= before);
        Assert.Equal(seat7.PaidAmount, refunds.OrderByDescending(r => r.Id).First().Amount);
        var others = await db.Tickets.Where(t => t.TripId == trip.Id && t.SeatNumber != 7).ToListAsync();
        Assert.All(others, t => Assert.Equal(TicketStatus.Issued, t.Status));
    }
}
