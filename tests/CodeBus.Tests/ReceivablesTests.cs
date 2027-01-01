using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الذمم المدينة (طلب المالك ٢٤ ديسمبر): التذكرة الآجلة ترحّل متبقيها على 1100 في نفس قيد البيع،
/// والسداد اللاحق يقفل 1100 — فلا إيراد مزدوج ولا ذمة بلا قيد.
/// </summary>
public class ReceivablesTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Office office, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "RC", Name = "مكتب الذمم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerRC", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRC", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-RC", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000077", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, office, trip);
    }

    [Fact(DisplayName = "بيع آجل: متبقي التذكرة يُرحَّل على 1100 في نفس القيد، والإيراد كامل")]
    public async Task Credit_Sale_Posts_Receivable_In_Same_Entry()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));

        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 5, PassengerName = "راكب آجل", PassengerPhone = "01000000051",
            PaidCash = 100m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType);
        var lines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(400m, lines.Sum(l => l.Debit));
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 100m);
        Assert.Contains(lines, l => l.AccountCode == "1100" && l.Debit == 300m);
        Assert.Equal(400m, lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit));
    }

    [Fact(DisplayName = "سداد المتبقي: يقفل 1100 ولا يضاعف الإيراد")]
    public async Task Settlement_Clears_Receivable()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));

        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 6, PassengerName = "راكب سداد", PassengerPhone = "01000000052",
            PaidCash = 100m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var ticketId = sale.Value!.First().Id;

        var settle = await booking.SettleAsync(actor, ticketId, 300m);
        Assert.True(settle.Succeeded, settle.Error);

        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(0m, lines.Where(l => l.AccountCode == "1100").Sum(l => l.Debit - l.Credit)); // الذمة أُقفلت بالكامل
        Assert.Equal(400m, lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit - l.Debit)); // الإيراد مرة واحدة
        var settleEntry = await db.JournalEntries.AsNoTracking()
            .OrderByDescending(e => e.Id).FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType);
        var settleLines = lines.Where(l => l.JournalEntryId == settleEntry.Id).ToList();
        Assert.Contains(settleLines, l => l.AccountCode == "1100" && l.Credit == 300m);
        Assert.Equal(settleLines.Sum(l => l.Debit), settleLines.Sum(l => l.Credit));
    }
}

/// <summary>
/// تكملة الذمم: تعديل التذكرة بتحصيل متبقٍ يقفل 1100 لا الإيراد، وإلغاء تذكرة آجلة يُسقط المتبقي.
/// </summary>
public class ReceivablesEditCancelTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Office office, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 15, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "RE", Name = "مكتب تعديل الذمم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerRE", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRE", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-RE1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000088", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, office, trip);
    }

    [Fact(DisplayName = "إلغاء تذكرة آجلة: يُسقط المتبقي من 1100 بلا حركة نقدية، ويبقى الدفتر متوازنًا")]
    public async Task Cancelling_Credit_Ticket_Writes_Off_Receivable()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 8, PassengerName = "راكب إلغاء", PassengerPhone = "01000000071",
            PaidCash = 100m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var ticketId = sale.Value!.First().Id;
        Assert.Equal(300m, (await db.JournalLines.AsNoTracking().ToListAsync()).Where(l => l.AccountCode == "1100").Sum(l => l.Debit - l.Credit));

        var cancel = await booking.CancelTicketAsync(ticketId, "إلغاء للاختبار", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(0m, lines.Where(l => l.AccountCode == "1100").Sum(l => l.Debit - l.Credit));   // الذمة أُسقطت
        // 100 رد نقدي على الراكب + 300 إسقاط متبقٍ = 400 مصروف على 5070
        Assert.Equal(400m, lines.Where(l => l.AccountCode == "5070").Sum(l => l.Debit - l.Credit));
        foreach (var e in await db.JournalEntries.AsNoTracking().ToListAsync())
        {
            var ls = lines.Where(l => l.JournalEntryId == e.Id).ToList();
            Assert.Equal(ls.Sum(l => l.Debit), ls.Sum(l => l.Credit));
        }
    }
}

/// <summary>
/// شاشة تعديل التذكرة (أمر المالك ٢٤ ديسمبر): زيادة «المدفوع» تسوية ذمة على 1100 لا إيراد جديد،
/// ونقل المبلغ بين طرق الدفع لا يمسّ الإيراد ولا الذمة، والتخفيض يعكس ذلك.
/// </summary>
public class EditScreenReceivableTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Office office, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 16, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "ED", Name = "مكتب تعديل الشاشة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerED", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerED", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-ED1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000099", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, office, trip);
    }

    [Fact(DisplayName = "تعديل: زيادة المدفوع تسوية ذمة 1100 لا إيراد — والإيراد يبقى 400")]
    public async Task Increasing_Paid_On_Edit_Settles_Receivable_Not_Revenue()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 3, PassengerName = "راكب تعديل ذمة", PassengerPhone = "01000000081",
            PaidCash = 100m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var id = sale.Value!.First().Id;

        var edit = await booking.UpdateTicketAsync(id, "راكب تعديل ذمة", "01000000081", null, null, null, null, null, null, null,
            actor, default, paidCash: 400m, paidWallet: 0m, paidInsta: 0m, paidSub: 0m);
        Assert.True(edit.Succeeded, edit.Error);

        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(400m, lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit - l.Debit)); // الإيراد مرة واحدة
        Assert.Equal(0m, lines.Where(l => l.AccountCode == "1100").Sum(l => l.Debit - l.Credit));   // الذمة أُقفلت
        Assert.Equal(400m, lines.Where(l => l.AccountCode == AccountingService.OfficeCashCode(office.Id)).Sum(l => l.Debit - l.Credit));
        foreach (var e in await db.JournalEntries.AsNoTracking().ToListAsync())
        {
            var ls = lines.Where(l => l.JournalEntryId == e.Id).ToList();
            Assert.Equal(ls.Sum(l => l.Debit), ls.Sum(l => l.Credit));
        }
    }

    [Fact(DisplayName = "تعديل: نقل المبلغ بين طرق الدفع لا يمسّ الإيراد ولا الذمة، والتخفيض يعيد الذمة")]
    public async Task Moving_Amount_Between_Methods_Changes_Nothing_But_Cash()
    {
        var (fx, db, actor, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 4, PassengerName = "راكب توزيع", PassengerPhone = "01000000082",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var id = sale.Value!.First().Id;

        // نقل 100 من النقدي إلى المحفظة: لا إيراد ولا ذمة، فقط حركة بين خزينتين
        var move = await booking.UpdateTicketAsync(id, "راكب توزيع", "01000000082", null, null, null, null, null, null, null,
            actor, default, paidCash: 300m, paidWallet: 100m, paidInsta: 0m, paidSub: 0m);
        Assert.True(move.Succeeded, move.Error);
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(400m, lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit - l.Debit));
        Assert.Equal(0m, lines.Where(l => l.AccountCode == "1100").Sum(l => l.Debit - l.Credit));
        Assert.Equal(300m, lines.Where(l => l.AccountCode == AccountingService.OfficeCashCode(office.Id)).Sum(l => l.Debit - l.Credit));
        Assert.Equal(100m, lines.Where(l => l.AccountCode == AccountingService.WalletAccount).Sum(l => l.Debit - l.Credit));

        // تخفيض المدفوع إلى 250: الذمة تعود 150، والنقدية تنقص 50، والإيراد كما هو
        var down = await booking.UpdateTicketAsync(id, "راكب توزيع", "01000000082", null, null, null, null, null, null, null,
            actor, default, paidCash: 250m, paidWallet: 0m, paidInsta: 0m, paidSub: 0m);
        Assert.True(down.Succeeded, down.Error);
        lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(400m, lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit - l.Debit));
        Assert.Equal(150m, lines.Where(l => l.AccountCode == "1100").Sum(l => l.Debit - l.Credit));
        Assert.Equal(250m, lines.Where(l => l.AccountCode == AccountingService.OfficeCashCode(office.Id)).Sum(l => l.Debit - l.Credit));
        foreach (var e in await db.JournalEntries.AsNoTracking().ToListAsync())
        {
            var ls = lines.Where(l => l.JournalEntryId == e.Id).ToList();
            Assert.Equal(ls.Sum(l => l.Debit), ls.Sum(l => l.Credit));
        }
    }
}
