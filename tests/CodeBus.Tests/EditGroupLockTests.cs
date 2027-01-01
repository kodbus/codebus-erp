using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شكوى المالك: «عند تعديل التذكرة لو حاجز تذكرتين تظهر تذكرة فقط».
/// القرار الأول (ديسمبر): الشاشة تعرض كل تذاكر الحجز ويختار واحدة يعدّلها وحدها.
/// القرار النهائي ٢٣ ديسمبر: كل مقاعد الحجز تُفتح في صفحة واحدة وتُعدَّل معًا وتُحفظ مرة واحدة.
/// </summary>
public class EditGroupLockTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "EG", Name = "مكتب التعديل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner5", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner5", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-EG", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000002", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-23", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip);
    }

    [Fact(DisplayName = "حجز بمقعدين: تعديل تذكرة واحدة لا يمسّ التذكرة الأخرى")]
    public async Task Editing_One_Ticket_Leaves_The_Other_Untouched()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 2, SeatList = "7,8", PassengerName = "راكب مقعدين", PassengerPhone = "01000000099",
            PaidCash = 300m, PaidWallet = 440m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal(2, sale.Value!.Count);
        var first = sale.Value.First(t => t.SeatNumber == 7);
        var second = sale.Value.First(t => t.SeatNumber == 8);
        var secondBefore = (second.PaidCash, second.PaidWallet, second.PaidAmount);

        // تعديل الأولى فقط: نقدي ١٥٠ ← ١٢٠
        var up = await booking.UpdateTicketAsync(first.Id, "راكب مقعدين", "01000000099", null, null, null, null, null, null, null,
            actor, default, paidCash: 120m, paidWallet: 220m, paidInsta: 0m, paidSub: 0m);
        Assert.True(up.Succeeded, up.Error);

        var secondAfter = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == second.Id);
        Assert.Equal(secondBefore.PaidCash, secondAfter.PaidCash);
        Assert.Equal(secondBefore.PaidWallet, secondAfter.PaidWallet);
        Assert.Equal(secondBefore.PaidAmount, secondAfter.PaidAmount);

        var adjust = await db.TreasuryTransactions.AsNoTracking().Where(x => x.Category == "تعديل فرق تذكرة").ToListAsync();
        Assert.All(adjust, x => Assert.Equal(first.Id, x.TicketId));
    }

    [Fact(DisplayName = "شاشة التعديل تفتح كل مقاعد الحجز في صفحة واحدة وتُحفظ مرة واحدة")]
    public void Edit_Screen_Opens_Every_Seat_In_One_Page()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        var edit = File.ReadAllText(Path.GetFullPath(Path.Combine(web, "Views", "Tickets", "Edit.cshtml")));
        // قاعدة المالك ٢٣ ديسمبر: صفحة واحدة بشكل شاشة البيع — اسم وهاتف وسعر ومال وملاحظة مرة واحدة،
        // والمقاعد في خانة واحدة (لا بطاقة لكل مقعد).
        Assert.Contains("GroupEditTickets", edit);
        Assert.Contains("seatTicketIds", edit);
        Assert.Contains("name=\"seatNumbers\"", edit);
        Assert.Contains("id=\"passengerName\"", edit);
        Assert.Contains("id=\"paidCash\"", edit);
        Assert.Contains("id=\"note\"", edit);
        Assert.Contains("حفظ التعديل", edit);
        Assert.DoesNotContain("تعديل التذكرة يخصّ التذكرة المختارة وحدها", edit);

        var controller = File.ReadAllText(Path.GetFullPath(Path.Combine(web, "Controllers", "TicketsController.cs")));
        Assert.Contains("GroupEditTickets", controller);
        Assert.Contains("UpdateGroupAsync", controller);
    }

    [Fact(DisplayName = "تعديل الحجز كاملًا: كل المقاعد تُحفظ مرة واحدة، والفشل لا يحفظ نصف تعديل")]
    public async Task Update_Group_Saves_All_Seats_Or_None()
    {
        var (fx, db, owner, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 7, PassengerName = "راكب أول", PassengerPhone = "01000000101",
            PaidCash = 200m, Count = 2
        }, owner, default);
        Assert.True(sale.Succeeded, sale.Error);
        var first = sale.Value!.First(t => t.SeatNumber == 7);
        var second = sale.Value!.First(t => t.SeatNumber == 8);

        var rows = new List<CodeBus.Core.Services.TicketEditRow>
        {
            new() { TicketId = first.Id, PassengerName = "اسم أول جديد", PassengerPhone = "01000000201", PaidCash = 150m },
            new() { TicketId = second.Id, PassengerName = "اسم ثاني جديد", PassengerPhone = "01000000202", PaidCash = 250m }
        };
        var ok = await booking.UpdateGroupAsync(first.Id, rows, owner, default);
        Assert.True(ok.Succeeded, ok.Error);
        var afterFirst = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == first.Id);
        var afterSecond = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == second.Id);
        Assert.Equal("اسم أول جديد", afterFirst.PassengerName);
        Assert.Equal("اسم ثاني جديد", afterSecond.PassengerName);

        // سطر فيه اسم قصير: يُرفض الحفظ كله ولا يتغير أي مقعد
        var bad = new List<CodeBus.Core.Services.TicketEditRow>
        {
            new() { TicketId = first.Id, PassengerName = "اسم ثالث", PaidCash = 100m },
            new() { TicketId = second.Id, PassengerName = "أ", PaidCash = 100m }
        };
        var fail = await booking.UpdateGroupAsync(first.Id, bad, owner, default);
        Assert.False(fail.Succeeded);
        var keptFirst = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == first.Id);
        Assert.Equal("اسم أول جديد", keptFirst.PassengerName);

        // مقعد مكرر في نفس الحفظة يُرفض
        var dup = new List<CodeBus.Core.Services.TicketEditRow>
        {
            new() { TicketId = first.Id, PassengerName = "اسم رابع", SeatNumber = 9 },
            new() { TicketId = second.Id, PassengerName = "اسم خامس", SeatNumber = 9 }
        };
        Assert.False((await booking.UpdateGroupAsync(first.Id, dup, owner, default)).Succeeded);
    }
}
