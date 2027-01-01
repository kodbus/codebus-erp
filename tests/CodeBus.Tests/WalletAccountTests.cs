using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حساب المحفظة الإلكترونية (طلب المالك ٢٤ ديسمبر): حساب مستقل 1011 «محفظة إلكترونية» تحت مجموعة النقدية،
/// تُرحَّل إليه حركات المحفظة وحدها من الآن، والقيود القديمة تبقى كما هي على حساب النقدية.
/// </summary>
public class WalletAccountTests
{
    [Fact(DisplayName = "دفتر الحسابات فيه حساب المحفظة 1011 باسمه تحت مجموعة النقدية")]
    public void Chart_Of_Accounts_Has_Wallet_Account()
    {
        Assert.Contains(AccountingService.Accounts, a => a.Code == "1030" && a.Name == "محفظة إلكترونية");
        Assert.Equal("محفظة إلكترونية", AccountingService.AccountName("1030"));
        Assert.StartsWith("10", AccountingService.WalletAccount);
        Assert.Equal("1010", AccountingService.CashAccount);
    }

    [Fact(DisplayName = "حركة محفظة: القيد مدين 1030 / دائن 4010، والنقدية تبقى على خزينة المكتب")]
    public async Task Wallet_Treasury_Row_Posts_To_Wallet_Account()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "WA", Name = "مكتب المحفظة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerW", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerW", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var booking = new BookingService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-WA", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000005", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;

        Assert.True((await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 1, PassengerName = "راكب نقدي", PassengerPhone = "01000000031", PaidCash = 400m
        }, actor)).Succeeded);
        Assert.True((await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 2, PassengerName = "راكب محفظة", PassengerPhone = "01000000032", PaidWallet = 400m
        }, actor)).Succeeded);

        var settings = new SettingsService(db);
        var posting = new TreasuryPostingService(db, audit, fx.Clock);
        await posting.PostPendingAsync(actor, default);

        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        var walletLine = lines.FirstOrDefault(l => l.AccountCode == "1030");
        Assert.NotNull(walletLine);
        Assert.Equal(400m, walletLine!.Debit);
        Assert.Equal(0m, walletLine.Credit);
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 400m);
        Assert.Equal(800m, lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));

        var accounting = new AccountingService(db, fx.Clock, audit, settings);
        var recon = await accounting.ReconcileAsync(null, default);
        Assert.Equal(0m, recon.Difference);
    }

    [Fact(DisplayName = "حركات قديمة بلا طريقة تبقى على حساب النقدية ولا تُمسّ")]
    public async Task Legacy_Rows_Without_Method_Stay_On_Cash()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "WL", Name = "مكتب قديم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerWL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerWL", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);

        // حركة قديمة بلا طريقة: تُضاف مباشرة كما كانت قبل التغيير (Method = null)
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow,
            Direction = LedgerDirection.In,
            Amount = 250m,
            Category = "بيع تذكرة",
            Description = "تذكرة قديمة - محفظة إلكترونية",
            UserId = actor.UserId,
            OfficeId = office.Id,
            ReferenceNumber = "OLD-1"
        });
        await db.SaveChangesAsync();

        var posting = new TreasuryPostingService(db, audit, fx.Clock);
        await posting.PostPendingAsync(actor, default);
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(lines, l => l.AccountCode == "1030");
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(office.Id) && l.Debit == 250m);
    }
}
