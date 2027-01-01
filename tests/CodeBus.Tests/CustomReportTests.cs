using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// التقرير المخصص (أمر المالك ٢٥ ديسمبر): المصدر والأعمدة والفترة يختارها المالك،
/// والصفوف تُبنى عند الطلب من نفس البيانات بلا تعريف محفوظ.
/// </summary>
public class CustomReportTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, Office Office, Trip Trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "CR", Name = "مكتب التقرير", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "crOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "crOwner", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-CR1", SeatCapacity = 20, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق التقرير", Phone = "01000000888", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-26", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, audit);
        var sale = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب التقرير", PassengerPhone = "01000000889", PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        return (fx, db, office, trip);
    }

    [Fact(DisplayName = "اختيار الأعمدة: يظهر ما اختاره المالك فقط وبنفس الترتيب")]
    public async Task Builds_Only_Selected_Columns()
    {
        var (fx, db, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var svc = new CustomReportService(db);
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var res = await svc.BuildAsync("tickets", from, to, new[] { "number", "passenger", "price" }, office.Id);
        Assert.Equal(new[] { "رقم التذكرة", "الراكب", "السعر" }, res.Columns.Select(c => c.Title));
        Assert.Single(res.Rows);
        Assert.Equal("راكب التقرير", res.Rows[0][1]);
        Assert.Equal("400.00", res.Rows[0][2]);

        // بلا اختيار: كل أعمدة المصدر
        var all = await svc.BuildAsync("tickets", from, to, null, office.Id);
        Assert.Equal(CustomReportService.Sources[0].Columns.Count, all.Columns.Count);
    }

    [Fact(DisplayName = "الفترة: التذاكر خارج الفترة لا تظهر، والرحلات تُفلتر بتاريخ الانطلاق")]
    public async Task Filters_By_Period()
    {
        var (fx, db, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var svc = new CustomReportService(db);

        // التذكرة صدرت الآن (٢٥ ديسمبر)
        var inside = await svc.BuildAsync("tickets", new DateTime(2026, 12, 20), new DateTime(2026, 12, 31), new[] { "number" }, office.Id);
        Assert.Single(inside.Rows);
        var outside = await svc.BuildAsync("tickets", new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), new[] { "number" }, office.Id);
        Assert.Empty(outside.Rows);

        // الرحلة في ٢٦ ديسمبر
        var tripsIn = await svc.BuildAsync("trips", new DateTime(2026, 12, 26), new DateTime(2026, 12, 27), new[] { "code", "line", "driver" }, office.Id);
        Assert.Single(tripsIn.Rows);
        Assert.Equal("سائق التقرير", tripsIn.Rows[0][2]);
        var tripsOut = await svc.BuildAsync("trips", new DateTime(2026, 12, 1), new DateTime(2026, 12, 20), new[] { "code" }, office.Id);
        Assert.Empty(tripsOut.Rows);
    }

    [Fact(DisplayName = "مصدر غير معروف يرجع للمصدر الافتراضي، والأعمدة الفارغة لا تُنتج تقريرًا فارغًا")]
    public async Task Falls_Back_Safely()
    {
        var (fx, db, office, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var svc = new CustomReportService(db);
        var res = await svc.BuildAsync("nonsense", new DateTime(2026, 12, 1), new DateTime(2027, 1, 1), Array.Empty<string>(), office.Id);
        Assert.Equal("التذاكر", res.SourceTitle);
        Assert.NotEmpty(res.Columns);
        Assert.Single(res.Rows);
    }
}
