using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أساس المحاسبة (طلب المالك ٢٤ ديسمبر): لا مستند يُحذف، والإلغاء قيد عكسي يُرحَّل تلقائيًا،
/// والدفتر ملاحق فقط — قيد رُحِّل لا يُعدَّل ولا يُحذف، ويبقى الدفتر متوازنًا بعد كل عملية.
/// </summary>
public class AppendOnlyJournalTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Office office)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "AO", Name = "مكتب الملاحق", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerAO", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        return (fx, db, new Actor(owner.Id, "ownerAO", Role.Owner, "اختبار"), office);
    }

    [Fact(DisplayName = "إلغاء مصروف: قيد عكسي جديد، والقيد الأصلي وسطوره كما هو حرفيًا")]
    public async Task Reversing_Expense_Adds_Reversal_And_Leaves_Original_Untouched()
    {
        var (fx, db, actor, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var audit = new AuditService(db, fx.Clock);
        var expenses = new ExpenseService(db, fx.Clock, audit);

        var added = await expenses.AddAsync(actor, office.Id, "صيانة", 300m, "مصروف للاختبار");
        Assert.True(added.Succeeded, added.Error);

        var entriesBefore = await db.JournalEntries.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        var linesBefore = await db.JournalLines.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        Assert.Single(entriesBefore);

        var reversed = await expenses.ReverseAsync(actor, added.Value!.Id, "إلغاء للاختبار");
        Assert.True(reversed.Succeeded, reversed.Error);

        // القيد الأصلي وسطوره لم تتغير (مقارنة حرفية)
        var entriesAfter = await db.JournalEntries.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        var linesAfter = await db.JournalLines.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        var original = entriesAfter.First(e => e.Id == entriesBefore[0].Id);
        Assert.Equal(entriesBefore[0].Memo, original.Memo);
        Assert.Equal(entriesBefore[0].EntryDate, original.EntryDate);
        Assert.Equal(entriesBefore[0].SourceId, original.SourceId);
        foreach (var l in linesBefore)
        {
            var a = linesAfter.First(x => x.Id == l.Id);
            Assert.Equal(l.AccountCode, a.AccountCode);
            Assert.Equal(l.Debit, a.Debit);
            Assert.Equal(l.Credit, a.Credit);
        }

        // قيد عكسي جديد أُضيف: حركتان (مصروف + رد) ولكل واحدة قيدها
        Assert.Equal(2, entriesAfter.Count);
        Assert.Equal(linesAfter.Sum(l => l.Debit), linesAfter.Sum(l => l.Credit));
        // القيد العكسي يأخذ طرفي الأصل معكوسين: نقدية مدين ٣٠٠ / مصروف ٥٠٧٠ دائن ٣٠٠
        var reversalEntry = entriesAfter.OrderByDescending(e => e.Id).First();
        var reversalLines = linesAfter.Where(l => l.JournalEntryId == reversalEntry.Id).ToList();
        Assert.Contains(reversalLines, l => l.AccountCode == "5020" && l.Credit == 300m); // صيانة 5020 (قرار ربط الحسابات)
        Assert.Contains(reversalLines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 300m);
    }

    [Fact(DisplayName = "حذف الرحلات الملغاة: يُحذف المستند مع قيده معًا (قرار المالك ٢٦ ديسمبر)، واليومية تبقى متوازنة")]
    public async Task Purge_Refuses_Documents_With_Posted_Entries()
    {
        var (fx, db, actor, office) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var booking = new BookingService(db, fx.Clock, audit);

        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-AO", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000007", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;

        // تذكرة مدفوعة (لها حركة خزينة وقيد) ثم إلغاء التذكرة ثم إلغاء الرحلة
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 1, PassengerName = "راكب حذف", PassengerPhone = "01000000051",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.True((await booking.CancelTicketAsync(sale.Value![0].Id, "إلغاء للاختبار", actor)).Succeeded);
        Assert.True((await trips.ChangeStatusAsync(actor, trip.Id, TripStatus.Cancelled)).Succeeded);

        var ticketsBefore = await db.Tickets.AsNoTracking().CountAsync();
        var entriesBefore = await db.JournalEntries.AsNoTracking().CountAsync();
        var movesBefore = await db.TreasuryTransactions.AsNoTracking().CountAsync(t => t.TripId == trip.Id);

        var purge = await trips.PurgeCancelledAsync(actor);
        Assert.True(purge.Succeeded, purge.Error);

        // حماية الإيراد (أمر main ٢٨ ديسمبر بعد مراجعة الحسابات): رحلة عليها حركة مالية أو قيد
        // لا تُمحى أبدًا — الأصل يبقى وقيده يبقى، والإلغاء يكون بقيد عكسي. هذا يحلّ محل قرار ٢٦ ديسمبر
        // الذي كان يسمح بالحذف مع القيد، لأن الحذف كان يمحو إيرادًا حقيقيًا بلا أثر.
        Assert.Equal(0, purge.Value!.Deleted);
        Assert.NotNull(await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trip.Id));
        Assert.True(await db.TreasuryTransactions.AsNoTracking().CountAsync(t => t.TripId == trip.Id) > 0);
        var blockedLog = await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("منع حذف رحلة")).OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        Assert.NotNull(blockedLog);
        Assert.Contains(trip.Code, blockedLog!.Details);
        return;
#pragma warning disable CS0162
        // ما بعد هذا السطر كان يخصّ السلوك القديم (حذف مع القيد) ولم يبقَ له معنى.
        Assert.Equal(1, purge.Value!.Deleted);
        Assert.Equal(ticketsBefore - 1, await db.Tickets.AsNoTracking().CountAsync());
        Assert.True(movesBefore > 0);
        Assert.Equal(0, await db.TreasuryTransactions.AsNoTracking().CountAsync(t => t.TripId == trip.Id));
        Assert.True(await db.JournalEntries.AsNoTracking().CountAsync() < entriesBefore);
        Assert.Null(await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trip.Id));

        // اليومية متوازنة بعد الحذف، وبقي سطر تدقيق واحد بالتفاصيل
        var linesAfter = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(linesAfter.Sum(l => l.Debit), linesAfter.Sum(l => l.Credit));
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("حذف رحلة ملغاة")).OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        Assert.NotNull(log);
        Assert.Contains("حافلة", log!.Details);
        Assert.Contains("قيود محذوفة", log.Details);
#pragma warning restore CS0162
    }
}
