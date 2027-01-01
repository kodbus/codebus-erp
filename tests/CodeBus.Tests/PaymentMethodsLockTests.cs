using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك: «خانات تكتب فيها المبالغ حسب طريقة الدفع» — أربع خانات على شاشة البيع:
/// نقدي · محفظة إلكترونية · إنستاباي · اشتراك. المدفوع مجموعها، والمتبقي = الإجمالي − المدفوع،
/// وكل خانة تُقيَّد في الخزينة بحركتها وطريقتها، والتقارير تفصل الطرق.
/// </summary>
public class PaymentMethodsLockTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Actor actor, Trip trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "PM", Name = "مكتب الطرق", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner2", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner2", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-PM", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000002", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-23", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return (fx, db, actor, trip);
    }

    [Fact(DisplayName = "أربع خانات: ٢٠٠ نقدي + ١٠٠ محفظة + ٦٠ إنستاباي + ٤٠ اشتراك = مدفوع ٤٠٠ وأربع حركات")]
    public async Task Four_Amounts_Post_Four_Treasury_Rows()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));

        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب أربع خانات", PassengerPhone = "01000000031",
            PaidCash = 200m, PaidWallet = 100m, PaidInsta = 60m, PaidSub = 40m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        var t = r.Value!;
        Assert.Equal(200m, t.PaidCash);
        Assert.Equal(100m, t.PaidWallet);
        Assert.Equal(60m, t.PaidInsta);
        Assert.Equal(40m, t.PaidSub);
        Assert.Equal(400m, t.PaidAmount);
        Assert.Equal(0m, t.DueAmount);
        Assert.Equal("mixed", t.PayMethod);

        var rows = await db.TreasuryTransactions.Where(x => x.TicketId == t.Id).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(4, rows.Count);
        Assert.Equal(200m, rows[0].Amount);
        Assert.Contains("نقدي", rows[0].Description);
        Assert.Equal(100m, rows[1].Amount);
        Assert.Contains("محفظة", rows[1].Description);
        Assert.Equal(60m, rows[2].Amount);
        Assert.Contains("إنستاباي", rows[2].Description);
        Assert.Equal(40m, rows[3].Amount);
        Assert.Contains("اشتراك", rows[3].Description);
        Assert.Equal(400m, rows.Sum(x => x.Amount));
    }

    [Fact(DisplayName = "إنستاباي وحدها: الطريقة insta وحركة واحدة باسمها")]
    public async Task Insta_Only_Sets_Method()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب إنستاباي", PassengerPhone = "01000000032",
            PaidCash = 0m, PaidWallet = 0m, PaidInsta = 400m, PaidSub = 0m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("insta", r.Value!.PayMethod);
        Assert.Equal(400m, r.Value.PaidInsta);
        Assert.Equal(0m, r.Value.PaidWallet);
        var rows = await db.TreasuryTransactions.Where(x => x.TicketId == r.Value.Id).ToListAsync();
        Assert.Single(rows);
        Assert.Contains("إنستاباي", rows[0].Description);
    }

    [Fact(DisplayName = "دفع جزئي: ١٠٠ نقدي فقط على ٤٠٠ → متبقٍ ٣٠٠")]
    public async Task Partial_Leaves_Due()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 4, PassengerName = "راكب جزئي", PassengerPhone = "01000000033",
            PaidCash = 100m, PaidWallet = 0m, PaidInsta = 0m, PaidSub = 0m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(100m, r.Value!.PaidAmount);
        Assert.Equal(300m, r.Value.DueAmount);
    }

    [Fact(DisplayName = "مجموع الخانات الأربع أكبر من السعر: يُرفض ولا تُصدر تذكرة")]
    public async Task Overpay_Across_Four_Is_Rejected()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 5, PassengerName = "راكب زائد", PassengerPhone = "01000000034",
            PaidCash = 300m, PaidWallet = 100m, PaidInsta = 100m, PaidSub = 0m
        }, actor);
        Assert.False(r.Succeeded);
        Assert.Equal("overpaid", r.Code);
    }

    [Fact(DisplayName = "إلغاء تذكرة بأربع خانات: يُرد كل جزء بطريقته، والمجموع كامل")]
    public async Task Cancel_Refunds_Each_Method()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 6, PassengerName = "راكب إلغاء", PassengerPhone = "01000000035",
            PaidCash = 150m, PaidWallet = 150m, PaidInsta = 100m, PaidSub = 0m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        var id = r.Value!.Id;

        var c = await booking.CancelTicketAsync(id, "اختبار", actor);
        Assert.True(c.Succeeded, c.Error);

        var refunds = await db.TreasuryTransactions
            .Where(x => x.TicketId == id && x.Direction == LedgerDirection.Out).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(3, refunds.Count);
        Assert.Equal(400m, refunds.Sum(x => x.Amount));
        Assert.Contains(refunds, x => x.Description.Contains("نقدي") && x.Amount == 150m);
        Assert.Contains(refunds, x => x.Description.Contains("محفظة") && x.Amount == 150m);
        Assert.Contains(refunds, x => x.Description.Contains("إنستاباي") && x.Amount == 100m);
    }

    [Fact(DisplayName = "بيع عدة مقاعد بأربع خانات: كل خانة تُقسَّم على المقاعد ولا يضيع قرش")]
    public async Task Multi_Seat_Splits_Four_Amounts_Evenly()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 2, SeatList = "7,8", PassengerName = "راكب مقعدين", PassengerPhone = "01000000036",
            PaidCash = 501m, PaidWallet = 199m, PaidInsta = 100m, PaidSub = 0m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(2, r.Value!.Count);
        Assert.Equal(800m, r.Value.Sum(x => x.PaidAmount));
        Assert.Equal(501m, r.Value.Sum(x => x.PaidCash));
        Assert.Equal(199m, r.Value.Sum(x => x.PaidWallet));
        Assert.Equal(100m, r.Value.Sum(x => x.PaidInsta));
        var ids = r.Value.Select(t => t.Id).ToList();
        var rows = await db.TreasuryTransactions.Where(x => ids.Contains(x.TicketId ?? 0)).ToListAsync();
        Assert.Equal(800m, rows.Sum(x => x.Amount));
    }

    [Fact(DisplayName = "تعديل التذكرة: الخزينة تُصحَّح بالفرق لكل طريقة، مع سطر تدقيق")]
    public async Task Edit_Corrects_Treasury_By_Difference_Per_Method()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 9, PassengerName = "راكب تعديل", PassengerPhone = "01000000037",
            PaidCash = 300m, PaidWallet = 100m, PaidInsta = 0m, PaidSub = 0m
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        var id = r.Value!.Id;

        // زيادة ٥٠ على الإنستاباي ونقص ٥٠ من النقدي: حركتان فقط، والمجموع لا يتغير.
        var up = await booking.UpdateTicketAsync(id, "راكب تعديل", "01000000037", null, null, null, null, null, null, null,
            actor, default, paidCash: 250m, paidWallet: 100m, paidInsta: 50m, paidSub: 0m);
        Assert.True(up.Succeeded, up.Error);

        var t = await db.Tickets.AsNoTracking().FirstAsync(x => x.Id == id);
        Assert.Equal(250m, t.PaidCash);
        Assert.Equal(50m, t.PaidInsta);
        Assert.Equal(400m, t.PaidAmount);

        var adjust = await db.TreasuryTransactions
            .Where(x => x.TicketId == id && x.Category == "تعديل فرق تذكرة").OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, adjust.Count);
        Assert.Contains(adjust, x => x.Direction == LedgerDirection.Out && x.Amount == 50m && x.Description.Contains("نقدي"));
        Assert.Contains(adjust, x => x.Direction == LedgerDirection.In && x.Amount == 50m && x.Description.Contains("إنستاباي"));

        var audit = await db.AuditLogs.AsNoTracking().Where(x => x.Action == "تعديل مدفوع تذكرة" && x.EntityId == id.ToString()).ToListAsync();
        Assert.Single(audit);
    }

    [Fact(DisplayName = "الشاشات والتقارير تعرض الخانات الأربع وتفصل الطرق")]
    public void Forms_And_Reports_Carry_Four_Amounts()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        string R(params string[] p) => File.ReadAllText(Path.GetFullPath(Path.Combine(web, Path.Combine(p))));

        var details = R("Views", "Trips", "Details.cshtml");
        Assert.Contains("asp-for=\"Booking.PaidCash\"", details);
        Assert.Contains("asp-for=\"Booking.PaidWallet\"", details);
        Assert.Contains("asp-for=\"Booking.PaidInsta\"", details);
        Assert.Contains("asp-for=\"Booking.PaidSub\"", details);
        Assert.Contains("name=\"Booking.PaidInsta\"", details); // نافذة البيع المتعدد
        Assert.Contains("name=\"Booking.PaidSub\"", details);
        Assert.Contains("tmPayCalc", details); // المدفوع والمتبقي يتحدثان مع الكتابة

        var edit = R("Views", "Tickets", "Edit.cshtml");
        // شاشة التعديل صارت تعديل الحجز كاملًا في صفحة واحدة (٢٣ ديسمبر): الحقول بأسماء سطور rows[i].
        Assert.Contains("paidInsta", edit);
        Assert.Contains("paidSubSum", edit);   // خانة الاشتراك معروضة (معطّلة) بقيمة الحجز
        Assert.Contains("window.edCalc", edit);      // الدالة معرَّفة لا مجرد استدعاء في oninput
        // ترتيب الحقول داخل كل مقعد كما في شاشة البيع.
        // ترتيب شاشة التعديل = ترتيب شاشة البيع (٢٣ ديسمبر): الاسم، الهاتف ووقت التحرك، المحطتان، المقعد، الشنط، السعر، المبالغ، طريقة الدفع، الملاحظة.
        var order = new[]
        {
            "id=\"passengerName\"", "id=\"passengerPhone\"", "id=\"boardingTime\"", "id=\"boardStationId\"",
            "id=\"alightStationId\"", "name=\"seatNumbers\"", "id=\"price\"", "id=\"paidCash\"", "id=\"paidWallet\"",
            "id=\"paidInsta\"", "id=\"edPmw\"", "id=\"note\"", "id=\"bags\"", "type=\"submit\""
        };
        var pos = -1;
        foreach (var marker in order)
        {
            var at = edit.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(at > pos, "ترتيب شاشة التعديل اختل عند: " + marker);
            pos = at;
        }

        var monthly = R("Controllers", "MonthlyReportController.cs");
        Assert.Contains("t.PaidInsta", monthly);
        Assert.Contains("t.PaidSub", monthly);

        var treasury = R("Controllers", "TreasuryController.cs");
        Assert.Contains("t.PaidInsta", treasury);
        Assert.Contains("t.PaidSub", treasury);

        var staff = File.ReadAllText(Path.GetFullPath(Path.Combine(web, "..", "CodeBus.Core", "Services", "StaffReportBuilder.cs")));
        Assert.Contains("x.PaidInsta", staff);
        Assert.Contains("x.PaidSub", staff);
    }
}
