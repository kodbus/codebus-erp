using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل المال في صفحة تعديل الحجز (طلب المالك ٢٤ ديسمبر):
/// تعديل غير مالي (اسم/وقت تحرك/مقعد) لا يغيّر مدفوع أي مقعد ولا طريقته ولا حركة خزينة ولا قيدًا محاسبيًا،
/// ويبقى استرداد مقعد واحد صحيحًا بعد التعديل. وتغيير إجمالي الحجز يحفظ توزيعة المقاعد ويحرّك الفرق فقط.
/// </summary>
public class GroupEditMoneyInvariantTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Trip trip, BookingService booking)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "MI", Name = "مكتب المال", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerM", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerM", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-MI", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000004", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip, new BookingService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "حجز مختلط المدفوع (مع تذكرة قديمة): تعديل غير مالي لا يمسّ أي مبلغ ولا خزينة ولا قيدًا")]
    public async Task NonMoney_Edit_Keeps_Every_Seat_And_The_Books_Untouched()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        // حجز ٣ مقاعد بمدفوعات وطرق مختلفة: مقعد ١ نقدي ٣٠٠، مقعد ٢ محفظة ٢٠٠، مقعد ٣ نقدي ٣٠٥
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 1, PassengerName = "راكب أول", PassengerPhone = "01000000011",
            PaidCash = 300m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var sale2 = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 2, PassengerName = "راكب ثانٍ", PassengerPhone = "01000000011",
            PaidWallet = 200m
        }, actor);
        Assert.True(sale2.Succeeded, sale2.Error);
        var sale3 = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 3, PassengerName = "راكب ثالث", PassengerPhone = "01000000011",
            PaidCash = 305m
        }, actor);
        Assert.True(sale3.Succeeded, sale3.Error);

        // نجعلهم حجزًا واحدًا، والمقعد ٣ «قديم»: مدفوعه في PaidAmount وحده
        var key = "GRP-MIXED";
        var tickets = await db.Tickets.OrderBy(t => t.SeatNumber).ToListAsync();
        foreach (var t in tickets) t.Group = key;
        var legacy = tickets.First(t => t.SeatNumber == 3);
        legacy.PaidCash = 0m; legacy.PaidWallet = 0m; legacy.PaidInsta = 0m; legacy.PaidSub = 0m;
        legacy.PaidAmount = 305m; legacy.PayMethod = "cash";
        await db.SaveChangesAsync();

        var before = await db.Tickets.AsNoTracking().OrderBy(t => t.SeatNumber)
            .Select(t => new { t.Id, t.SeatNumber, t.PaidAmount, t.PaidCash, t.PaidWallet, t.PaidInsta, t.PaidSub, t.PayMethod, t.Price })
            .ToListAsync();
        var treasuryBefore = await db.TreasuryTransactions.AsNoTracking()
            .Select(x => new { x.Id, x.Direction, x.Amount, x.TicketId }).ToListAsync();
        var journalBefore = await db.JournalEntries.AsNoTracking().Select(x => new { x.Id, x.Memo }).ToListAsync();
        var linesBefore = await db.JournalLines.AsNoTracking().Select(x => new { x.Id, x.AccountCode, x.Debit, x.Credit }).ToListAsync();

        // تعديل غير مالي: اسم جديد + وقت تحرك + نقل المقعد ٣ إلى ٤ — والمبالغ كما هي في الصفحة (تُقرأ من التذاكر)
        var group = await db.Tickets.AsNoTracking().Where(t => (t.Group ?? t.TicketNumber) == key).OrderBy(t => t.SeatNumber).ToListAsync();
        var rows = BookingService.BuildGroupRows(group, new BookingService.TicketGroupEditInput
        {
            PassengerName = "اسم بعد التعديل",
            PassengerPhone = "01000000011",
            BoardingTime = "19:30",
            Price = 370m,
            SeatNumbers = new[] { 1, 2, 4 },
            PaidCash = group.Sum(t => BookingService.EffectivePaid(t, "cash")),
            PaidWallet = group.Sum(t => BookingService.EffectivePaid(t, "wallet")),
            PaidInsta = 0m
        });
        var res = await booking.UpdateGroupAsync(before[0].Id, rows, actor);
        Assert.True(res.Succeeded, res.Error);

        // ١) مدفوع كل مقعد وطريقته كما هي تمامًا (لا إعادة توزيع ولا مسح)
        var after = await db.Tickets.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
        Assert.Equal(before.Count, after.Count);
        foreach (var b in before)
        {
            var a = after.First(t => t.Id == b.Id);
            Assert.Equal(b.PaidAmount, a.PaidAmount);
            Assert.Equal(b.PaidWallet, a.PaidWallet);
            Assert.Equal(b.PaidInsta, a.PaidInsta);
            Assert.Equal(b.PaidSub, a.PaidSub);
            Assert.Equal(b.PayMethod, a.PayMethod);
            // التذكرة القديمة تُطبَّع داخليًا على خانتها عند الحفظ، ومجموعها لا يتغير
            Assert.Equal(b.PaidCash + b.PaidWallet + b.PaidInsta + b.PaidSub, a.PaidCash + a.PaidWallet + a.PaidInsta + a.PaidSub);
        }
        // الاسم والوقت والمقعد تغيّرت كما طُلب
        Assert.All(after, t => Assert.Equal("اسم بعد التعديل", t.PassengerName));
        Assert.All(after, t => Assert.Equal("19:30", t.BoardingTime));
        Assert.Contains(after, t => t.SeatNumber == 4);

        // ٢) لا حركة خزينة جديدة ولا تغيّر أي حركة، ولا قيد محاسبي واحد تغيّر
        var treasuryAfter = await db.TreasuryTransactions.AsNoTracking().Select(x => new { x.Id, x.Direction, x.Amount, x.TicketId }).ToListAsync();
        Assert.Equal(treasuryBefore.Count, treasuryAfter.Count);
        foreach (var b in treasuryBefore)
        {
            var a = treasuryAfter.First(x => x.Id == b.Id);
            Assert.Equal(b.Amount, a.Amount);
            Assert.Equal(b.Direction, a.Direction);
            Assert.Equal(b.TicketId, a.TicketId);
        }
        var journalAfter = await db.JournalEntries.AsNoTracking().Select(x => new { x.Id, x.Memo }).ToListAsync();
        Assert.Equal(journalBefore.Count, journalAfter.Count);
        foreach (var b in journalBefore)
        {
            var a = journalAfter.First(x => x.Id == b.Id);
            Assert.Equal(b.Memo, a.Memo);
        }
        var linesAfter = await db.JournalLines.AsNoTracking().Select(x => new { x.Id, x.AccountCode, x.Debit, x.Credit }).ToListAsync();
        Assert.Equal(linesBefore.Count, linesAfter.Count);
        foreach (var b in linesBefore)
        {
            var a = linesAfter.First(x => x.Id == b.Id);
            Assert.Equal(b.AccountCode, a.AccountCode);
            Assert.Equal(b.Debit, a.Debit);
            Assert.Equal(b.Credit, a.Credit);
        }

        // ٣) استرداد مقعد واحد بعد التعديل ما زال صحيحًا بمبلغه هو
        var seatTwo = after.First(t => t.SeatNumber == 2);
        var refund = await booking.CancelTicketAsync(seatTwo.Id, "استرداد فحص", actor);
        Assert.True(refund.Succeeded, refund.Error);
        var refunded = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == seatTwo.Id);
        Assert.Equal(TicketStatus.Cancelled, refunded.Status);
        // مقعد ٢ كان مدفوعًا ٢٠٠ محفظة — فيجب أن يعود ٢٠٠ محفظة لا غير
        var outRows = await db.TreasuryTransactions.AsNoTracking()
            .Where(x => x.TicketId == seatTwo.Id && x.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Equal(200m, outRows.Sum(x => x.Amount));
    }

    [Fact(DisplayName = "تغيير إجمالي مدفوع الحجز (تخفيض): يُحفظ توزيع المقاعد ويُحرَّك الفرق فقط في الخزينة")]
    public async Task Changing_Group_Payment_Moves_Only_The_Difference()
    {
        var (fx, db, actor, trip, booking) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 3, SeatList = "1,2,3", PassengerName = "راكب الحجز",
            PassengerPhone = "01000000022", PaidCash = 1110m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var before = await db.Tickets.AsNoTracking().OrderBy(t => t.SeatNumber).ToListAsync();
        Assert.All(before, t => Assert.Equal(370m, t.PaidCash));

        var group = await db.Tickets.AsNoTracking().OrderBy(t => t.SeatNumber).ToListAsync();
        var rows = BookingService.BuildGroupRows(group, new BookingService.TicketGroupEditInput
        {
            PassengerName = "راكب الحجز",
            PassengerPhone = "01000000022",
            Price = 370m,
            SeatNumbers = new[] { 1, 2, 3 },
            PaidCash = 1110m - 110m // تخفيض ١١٠ على الحجز كله
        });
        var res = await booking.UpdateGroupAsync(before[0].Id, rows, actor);
        Assert.True(res.Succeeded, res.Error);

        var after = await db.Tickets.AsNoTracking().OrderBy(t => t.SeatNumber).ToListAsync();
        // المقعدان الأولان كما هما، والتخفيض كله على آخر مقعد
        Assert.Equal(370m, after[0].PaidCash);
        Assert.Equal(370m, after[1].PaidCash);
        Assert.Equal(260m, after[2].PaidCash);
        Assert.Equal(1000m, after.Sum(t => t.PaidAmount));

        // الخزينة: حركة واحدة فقط بمقدار الفرق ١١٠ خروجًا
        var adjust = await db.TreasuryTransactions.AsNoTracking().Where(x => x.Category == "تعديل فرق تذكرة").ToListAsync();
        Assert.Single(adjust);
        Assert.Equal(110m, adjust[0].Amount);
        Assert.Equal(LedgerDirection.Out, adjust[0].Direction);
    }
}
