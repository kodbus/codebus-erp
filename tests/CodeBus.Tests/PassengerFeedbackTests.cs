using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تعديل المالك ٢٥ ديسمبر (251459440 · 251471656 · 251472857): صفحة الراكب العامة فيها خمسة بنود،
/// لا اسم راكب كامل ولا رقم على الصفحة، ولا تقييم/شكوى بعد ٧ أيام، واسم ورقم من قيّم/اشتكى في تقرير الإدارة فقط.
/// </summary>
public class PassengerFeedbackTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Clerk, Trip Trip,
        int Ticket, ReviewService Svc);

    private static async Task<Fx> SetupAsync(bool withPhone = true, DateTime? departure = null)
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "FB", Name = "مكتب الشكاوى", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "fbClerk", FullName = "موظف الحجز أحمد", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "fbClerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "fbClerk", Role.Owner, "اختبار", office.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-FB1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق الشكاوى", Phone = "01000000801", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(mgr, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, audit);
        var sale = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 4, PassengerName = "محمود أحمد الكودي",
            PassengerPhone = withPhone ? "01000000802" : null, PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        if (departure is not null)
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Trips\" SET \"DepartureAtUtc\" = {0} WHERE \"Id\" = {1}",
                departure.Value.ToString("yyyy-MM-ddTHH:mm:ss"), trip.Id);
        return new Fx(fx, db, office, actor, trip, sale.Value!.Id, new ReviewService(db, fx.Clock));
    }

    [Fact(DisplayName = "تقييم موظف الحجز: يُسجَّل مرة واحدة، والاسم والرقم يُؤخذان من التذكرة تلقائيًا")]
    public async Task Employee_Rating_Takes_Identity_From_Ticket()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var row = await f.Svc.EnsureForTicketAsync(f.Ticket);
        var ok = await f.Svc.SubmitEmployeeAsync(row.Token, 5, "خدمة ممتازة", null, null);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(5, ok.Value!.EmployeeRating);
        Assert.Equal("محمود أحمد الكودي", ok.Value.ReviewerName);
        Assert.Equal("01000000802", ok.Value.ReviewerPhone);

        var twice = await f.Svc.SubmitEmployeeAsync(row.Token, 1, null, null, null);
        Assert.False(twice.Succeeded);
        Assert.Equal("already_submitted", twice.Code);
    }

    [Fact(DisplayName = "تقييم السائق: نجوم وملاحظة اختيارية، ويُرفض التقييم خارج ١–٥")]
    public async Task Driver_Rating_Validates_Stars()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var row = await f.Svc.EnsureForTicketAsync(f.Ticket);
        Assert.False((await f.Svc.SubmitDriverAsync(row.Token, 0, null, null, null)).Succeeded);
        Assert.False((await f.Svc.SubmitDriverAsync(row.Token, 6, null, null, null)).Succeeded);
        var ok = await f.Svc.SubmitDriverAsync(row.Token, 4, null, null, null);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(4, ok.Value!.DriverRating);
    }

    [Fact(DisplayName = "شكوى: النص إلزامي والصورة اختيارية، وتصل في السجل الإداري")]
    public async Task Complaint_Requires_Text()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var row = await f.Svc.EnsureForTicketAsync(f.Ticket);
        var empty = await f.Svc.SubmitComplaintAsync(row.Token, "  ", null, null, null);
        Assert.False(empty.Succeeded);
        Assert.Equal("text_required", empty.Code);

        var ok = await f.Svc.SubmitComplaintAsync(row.Token, "الحافلة تأخرت ساعة عن الموعد", null, null, null);
        Assert.True(ok.Succeeded, ok.Error);

        var log = await f.Svc.AdminRowsAsync();
        Assert.Single(log);
        Assert.Contains("تأخرت", log[0].ComplaintText);
        Assert.Equal("محمود أحمد الكودي", log[0].ReviewerName);
    }

    [Fact(DisplayName = "لا تقييم ولا شكوى بعد ٧ أيام من الرحلة")]
    public async Task Window_Closes_After_Seven_Days()
    {
        var f = await SetupAsync(departure: new DateTime(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc));
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var row = await f.Svc.EnsureForTicketAsync(f.Ticket);
        var emp = await f.Svc.SubmitEmployeeAsync(row.Token, 5, null, null, null);
        Assert.False(emp.Succeeded);
        Assert.Equal("window_closed", emp.Code);
        Assert.Equal("window_closed", (await f.Svc.SubmitDriverAsync(row.Token, 5, null, null, null)).Code);
        Assert.Equal("window_closed", (await f.Svc.SubmitComplaintAsync(row.Token, "شكوى متأخرة", null, null, null)).Code);
    }

    [Fact(DisplayName = "الصفحة العامة: اسم مختصر بلا اسم كامل ولا رقم، وتطلب الاسم والرقم عند غيابهما")]
    public async Task Public_Page_Hides_Full_Name_And_Asks_When_Missing()
    {
        var f = await SetupAsync(withPhone: false);
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var row = await f.Svc.EnsureForTicketAsync(f.Ticket);
        var info = await f.Svc.PublicInfoAsync(row.Token);
        Assert.NotNull(info);
        Assert.Equal("محمود", info!.ShortName);
        Assert.DoesNotContain("الكودي", info.ShortName);
        Assert.True(info.NeedsIdentity);
        Assert.Null(info.ReviewerPhone);

        // بلا اسم ولا رقم: يُرفض
        Assert.Equal("name_required", (await f.Svc.SubmitEmployeeAsync(row.Token, 4, null, null, null)).Code);
        Assert.Equal("phone_required", (await f.Svc.SubmitEmployeeAsync(row.Token, 4, null, "سالم", "123")).Code);

        // مع الاسم والرقم: يُقبل ويُحفظ في السجل الإداري
        var ok = await f.Svc.SubmitEmployeeAsync(row.Token, 4, null, "سالم علي", "01000000899");
        Assert.True(ok.Succeeded, ok.Error);
        var log = await f.Svc.AdminRowsAsync();
        Assert.Equal("سالم علي", log[0].ReviewerName);
        Assert.Equal("01000000899", log[0].ReviewerPhone);
    }

    [Fact(DisplayName = "مكان الصعود: رابط الخريطة من الإحداثيات أو الرابط، وبدونهما لا خريطة")]
    public void Map_Link_From_Coordinates_Or_Url()
    {
        Assert.Null(ReviewService.MapLinkFor(null, null, null));
        Assert.Equal("https://www.google.com/maps?q=29.9,31.2", ReviewService.MapLinkFor(29.9m, 31.2m, null));
        Assert.Equal("https://maps.app.goo.gl/x", ReviewService.MapLinkFor(null, null, "https://maps.app.goo.gl/x"));
        Assert.Equal("https://maps.app.goo.gl/x", ReviewService.MapLinkFor(1m, 2m, "https://maps.app.goo.gl/x"));
    }
}
