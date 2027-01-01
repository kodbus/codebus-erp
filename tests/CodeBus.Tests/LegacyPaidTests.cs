using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شكوى المالك ٢٤ ديسمبر: في صفحة تعديل التذكرة الإجمالي ١١١٠ (٣ × ٣٧٠) لكن خانة المدفوع ٣٧٠،
/// وسطر الحساب يقول مدفوع ١١١٠ ومتبقٍ ٠. السبب: تذاكر قديمة مدفوعة محفوظة في PaidAmount وحده
/// والخانات الأربع أصفار. القاعدة: الخانات والإجمالي وسطر الحساب تتفق، والخزينة لا تُحرَّك وهميًا.
/// </summary>
public class LegacyPaidTests
{
    [Fact(DisplayName = "تذكرة قديمة: PaidAmount يُسقَط على خانة طريقة دفعها")]
    public void Normalize_Moves_Legacy_Amount_To_Its_Box()
    {
        var cash = new Ticket { PaidAmount = 370m, PayMethod = "cash" };
        BookingService.NormalizeLegacyPaid(cash);
        Assert.Equal(370m, cash.PaidCash);
        Assert.Equal(0m, cash.PaidWallet);

        var wallet = new Ticket { PaidAmount = 200m, PayMethod = "wallet" };
        BookingService.NormalizeLegacyPaid(wallet);
        Assert.Equal(200m, wallet.PaidWallet);
        Assert.Equal(0m, wallet.PaidCash);

        // تذكرة لها مبلغ في الخانات أصلًا لا تُلمس
        var modern = new Ticket { PaidAmount = 370m, PaidCash = 100m, PaidWallet = 270m, PayMethod = "mixed" };
        BookingService.NormalizeLegacyPaid(modern);
        Assert.Equal(100m, modern.PaidCash);
        Assert.Equal(270m, modern.PaidWallet);
    }

    [Fact(DisplayName = "المدفوع الفعلي: يُقرأ من الخانات، ومن PaidAmount للتذاكر القديمة")]
    public void Effective_Paid_Falls_Back_To_Legacy_Amount()
    {
        Assert.Equal(370m, BookingService.EffectivePaid(new Ticket { PaidAmount = 370m, PayMethod = "cash" }, "cash"));
        Assert.Equal(0m, BookingService.EffectivePaid(new Ticket { PaidAmount = 370m, PayMethod = "cash" }, "wallet"));
        Assert.Equal(150m, BookingService.EffectivePaid(new Ticket { PaidCash = 150m, PaidAmount = 150m }, "cash"));
    }

    [Fact(DisplayName = "حجز ٣ مقاعد قديم: حفظ الصفحة لا يحرّك الخزينة ولا يضاعف المدفوع")]
    public async Task Saving_A_Legacy_Booking_Does_Not_Touch_Treasury()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LG", Name = "مكتب قديم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        var owner = new AppUser { UserName = "ownerL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerL", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-LG", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000003", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;

        var booking = new BookingService(db, fx.Clock, audit);
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 3, SeatList = "1,2,3", PassengerName = "راكب قديم", PassengerPhone = "01000000010",
            PaidCash = 1110m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        // نجعلها «قديمة»: PaidAmount وحده والخانات أصفار (كما في بيانات المالك)
        foreach (var t in await db.Tickets.ToListAsync())
        {
            t.PaidCash = 0m; t.PaidWallet = 0m; t.PaidInsta = 0m; t.PaidSub = 0m;
            t.PaidAmount = 370m; t.PayMethod = "cash";
        }
        await db.SaveChangesAsync();
        var treasuryBefore = await db.TreasuryTransactions.CountAsync();

        var anchor = (await db.Tickets.OrderBy(t => t.Id).FirstAsync()).Id;
        var ids = await db.Tickets.OrderBy(t => t.Id).Select(t => t.Id).ToListAsync();
        var rows = ids.Select(id => new TicketEditRow { TicketId = id, PassengerName = "راكب قديم معدّل", PaidCash = 370m }).ToList();
        var res = await booking.UpdateGroupAsync(anchor, rows, actor);
        Assert.True(res.Succeeded, res.Error);

        // لا حركة خزينة جديدة: الفرق صفر لأن القديم اعتُبر مدفوعًا
        Assert.Equal(treasuryBefore, await db.TreasuryTransactions.CountAsync());
        var after = await db.Tickets.OrderBy(t => t.Id).ToListAsync();
        Assert.All(after, t => Assert.Equal(370m, t.PaidCash));
        Assert.All(after, t => Assert.Equal(370m, t.PaidAmount));
    }
}
