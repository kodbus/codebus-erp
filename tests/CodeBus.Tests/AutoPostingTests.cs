using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أساس المحاسبة (طلب المالك ٢٤ ديسمبر): كل مستند يرحّل قيده المتوازن تلقائيًا وفي نفس المعاملة،
/// ولا شيء يُرحَّل باليد. وإن رجع المستند رجع قيده معه (لا قيد بلا مستند).
/// </summary>
public class AutoPostingTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Office office, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "AP", Name = "مكتب الترحيل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerAP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerAP", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-AP", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000006", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, office, trip);
    }

    private static async Task AssertBalancedAsync(CodeBusDbContext db, string sourceType)
    {
        var entries = await db.JournalEntries.AsNoTracking().Where(e => e.SourceType == sourceType).ToListAsync();
        Assert.NotEmpty(entries);
        foreach (var e in entries)
        {
            var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == e.Id).ToListAsync();
            Assert.Equal(2, lines.Count);
            Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
            Assert.True(lines.Sum(l => l.Debit) > 0m);
        }
    }

    [Fact(DisplayName = "بيع تذكرة: قيد يومية متوازن يُنشأ تلقائيًا بلا أي ترحيل يدوي")]
    public async Task Ticket_Sale_Posts_Entry_Automatically()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));

        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 1, PassengerName = "راكب ترحيل", PassengerPhone = "01000000041",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        // لا استدعاء لأي خدمة ترحيل: القيد موجود فورًا
        await AssertBalancedAsync(db, TreasuryPostingService.SourceType);
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 400m);
        Assert.Contains(lines, l => l.AccountCode == "4010" && l.Credit == 400m);
    }

    [Fact(DisplayName = "مصروف: قيد متوازن تلقائيًا (5070 مدين / نقدية دائن)")]
    public async Task Expense_Posts_Entry_Automatically()
    {
        var (fx, db, actor, office, _trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var expenses = new ExpenseService(db, fx.Clock, new AuditService(db, fx.Clock));

        var added = await expenses.AddAsync(actor, office.Id, "وقود", 250m, "مصروف ترحيل");
        Assert.True(added.Succeeded, added.Error);

        await AssertBalancedAsync(db, TreasuryPostingService.SourceType);
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == "5010" && l.Debit == 250m); // وقود 5010
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Credit == 250m);
    }

    [Fact(DisplayName = "نفس المعاملة: مستند يفشل في منتصفه لا يترك قيدًا ولا حركة خزينة")]
    public async Task Failed_Document_Leaves_No_Entry()
    {
        var (fx, db, actor, _office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));

        var first = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 5, PassengerName = "راكب سابق", PassengerPhone = "01000000044",
            PaidCash = 400m
        }, actor);
        Assert.True(first.Succeeded, first.Error);
        var entriesAfterFirst = await db.JournalEntries.AsNoTracking().CountAsync();
        var treasuryAfterFirst = await db.TreasuryTransactions.AsNoTracking().CountAsync();

        var failed = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 2, SeatList = "5,6", PassengerName = "راكب فاشل", PassengerPhone = "01000000045",
            PaidCash = 800m
        }, actor);
        Assert.False(failed.Succeeded);

        db.ChangeTracker.Clear();
        Assert.Equal(entriesAfterFirst, await db.JournalEntries.AsNoTracking().CountAsync());
        Assert.Equal(treasuryAfterFirst, await db.TreasuryTransactions.AsNoTracking().CountAsync());
        Assert.Single(await db.Tickets.AsNoTracking().ToListAsync());
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }

    [Fact(DisplayName = "رد التذكرة: القيد العكسي يُرحَّل تلقائيًا ويبقى الدفتر متوازنًا")]
    public async Task Refund_Posts_Reversal_Automatically()
    {
        var (fx, db, actor, _office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 3, PassengerName = "راكب رد", PassengerPhone = "01000000043",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var ticket = sale.Value![0];

        var cancel = await booking.CancelTicketAsync(ticket.Id, "رد ترحيل", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        // حركتان (قبض ورد) ولكل واحدة قيدها، والمجموع مدين = دائن
        var entries = await db.JournalEntries.AsNoTracking().Where(e => e.SourceType == TreasuryPostingService.SourceType).ToListAsync();
        Assert.Equal(2, entries.Count);
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Contains(lines, l => l.AccountCode == "5070" && l.Debit == 400m); // الرد: مردودات مدين
    }
}
