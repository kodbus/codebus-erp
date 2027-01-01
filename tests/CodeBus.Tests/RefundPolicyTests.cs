using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شرائح رسوم الإلغاء (طلب المالك ٢٤ ديسمبر): النسبة تُحدَّد بالساعات المتبقية قبل الانطلاق،
/// وبلا شرائح = لا رسم (السلوك الحالي لا يتغيّر حتى يضبط المالك الشرائح).
/// </summary>
public class RefundPolicyTests
{
    private static readonly IReadOnlyList<RefundPolicyService.Tier> Tiers = new List<RefundPolicyService.Tier>
    {
        new(48, 20), new(24, 50), new(6, 75), new(0, 100)
    };

    [Theory(DisplayName = "الشريحة المناسبة حسب الساعات قبل الانطلاق")]
    [InlineData(72, 20)]
    [InlineData(48, 20)]
    [InlineData(30, 50)]
    [InlineData(24, 50)]
    [InlineData(10, 75)]
    [InlineData(6, 75)]
    [InlineData(2, 100)]
    [InlineData(0, 100)]
    public void Fee_Percent_By_Hours(int hours, int expected)
        => Assert.Equal(expected, RefundPolicyService.FeePercentFor(Tiers, TimeSpan.FromHours(hours)));

    [Fact(DisplayName = "بلا شرائح مضبوطة: لا رسم إطلاقًا")]
    public void No_Tiers_Means_No_Fee()
        => Assert.Equal(0, RefundPolicyService.FeePercentFor(Array.Empty<RefundPolicyService.Tier>(), TimeSpan.FromHours(1)));

    [Fact(DisplayName = "إلغاء قبل 30 ساعة بشريحة 20%: يُرد 80% من المدفوع فقط، والفرق يبقى إيرادًا")]
    public async Task Cancel_With_Tiers_Refunds_Net_Of_Fee()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "RF", Name = "مكتب الرسوم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerRF", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRF", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-RF1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000777", OfficeId = office.Id })).Value!;
        // رحلة بعد ٧٢ ساعة من الآن → شريحة ٢٠٪
        var departure = fx.Clock.UtcNow.AddHours(72);
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = Fmt.ToCairo(departure).ToString("yyyy-MM-dd"), Time = Fmt.ToCairo(departure).ToString("HH:mm"),
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 1, PassengerName = "راكب رسوم", PassengerPhone = "01000000788",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        var settings = new SettingsService(db);
        await new RefundPolicyService(settings, db).SaveAsync(Tiers, "forfeit");

        var cancel = await booking.CancelTicketAsync(sale.Value!.First().Id, "إلغاء قبل ٧٢ ساعة", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        var refunds = await db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.Category == "إلغاء تذكرة" && m.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Single(refunds);
        Assert.Equal(320m, refunds[0].Amount);   // 400 − 20%
    }
}

/// <summary>
/// قفل عيب (أمر المالك ٢٤ ديسمبر): الردّ يُقيَّد على **مكتب التحصيل** (مكتب التذكرة)،
/// لا على مكتب الرحلة — وإلا تسالبت خزينة المكتب الذي ردّ عن راكب دفع في مكتب آخر.
/// </summary>
public class RefundOfficeTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Office a, Office b, Actor actor)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var a = new Office { Code = "ROA", Name = "مكتب الرحلة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var b = new Office { Code = "ROB", Name = "مكتب التحصيل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerRO", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = a.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        return (fx, db, a, b, new Actor(owner.Id, "ownerRO", Role.Owner, "اختبار", a.Id));
    }

    private static async Task<Trip> TripAsync(CodeBusDbContext db, TestDb fx, Actor actor, Office office)
    {
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-RO-" + office.Code, SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق " + office.Code, Phone = "01000000" + office.Id.ToString("000"), OfficeId = office.Id })).Value!;
        var departure = fx.Clock.UtcNow.AddHours(72);
        return (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← رمسيس", OriginCity = "جهينة", DestinationCity = "رمسيس",
            Date = Fmt.ToCairo(departure).ToString("yyyy-MM-dd"), Time = Fmt.ToCairo(departure).ToString("HH:mm"),
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 370m, OfficeId = office.Id
        })).Value!;
    }

    [Fact(DisplayName = "الردّ يذهب إلى مكتب التحصيل ولو كانت الرحلة لمكتب آخر")]
    public async Task Refund_Goes_To_Collecting_Office()
    {
        var (fx, db, a, b, actor) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var trip = await TripAsync(db, fx, actor, a);
        var ticket = new Ticket
        {
            TicketNumber = "T-RO-1", TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب تحصيل",
            Price = 370m, PaidAmount = 370m, PaidCash = 370m, Status = TicketStatus.Issued,
            IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = actor.UserId, OfficeId = a.Id
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 370m, Method = "cash",
            Category = "تحصيل تذكرة", Description = "تحصيل", TicketId = ticket.Id, TripId = trip.Id,
            UserId = actor.UserId, OfficeId = b.Id
        });
        await db.SaveChangesAsync();

        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var cancel = await booking.CancelTicketAsync(ticket.Id, "اختبار مكتب التحصيل", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        var refund = await db.TreasuryTransactions.AsNoTracking()
            .SingleAsync(m => m.TicketId == ticket.Id && m.Category == "إلغاء تذكرة");
        Assert.Equal(b.Id, refund.OfficeId);
        Assert.NotEqual(a.Id, refund.OfficeId);
    }

    [Fact(DisplayName = "بلا حركة قبض: الردّ على مكتب التذكرة نفسه لا مكتب الرحلة")]
    public async Task Refund_Falls_Back_To_Ticket_Office()
    {
        var (fx, db, a, b, actor) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var trip = await TripAsync(db, fx, actor, a);
        var ticket = new Ticket
        {
            TicketNumber = "T-RO-2", TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب بلا قبض",
            Price = 370m, PaidAmount = 370m, PaidCash = 370m, Status = TicketStatus.Issued,
            IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = actor.UserId, OfficeId = b.Id
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();

        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var cancel = await booking.CancelTicketAsync(ticket.Id, "اختبار بلا قبض", actor);
        Assert.True(cancel.Succeeded, cancel.Error);

        var refund = await db.TreasuryTransactions.AsNoTracking()
            .SingleAsync(m => m.TicketId == ticket.Id && m.Category == "إلغاء تذكرة");
        Assert.Equal(b.Id, refund.OfficeId);
    }
}
