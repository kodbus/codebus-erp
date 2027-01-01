using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// الرحلة الخارجية بسعر رحلة كاملة (طلب المالك ٢٧ ديسمبر): التكلفة الفعلية تجمع الأجور والوقود
/// والإكرامية والكارتات وعمولة الوكيل والمبيت ورسوم الطريق وأجر الانتظار،
/// وسعر البيع المقترح = التكلفة + الهامش (٢٥٪ افتراضيًا) مقرَّبة لأعلى إلى ٥٠ ج.م،
/// والباقي على الجهة = سعر البيع − العربون.
/// </summary>
public class ExtTripPricingTests
{
    private static async Task<(TestDb Fx, CodeBus.Core.Data.CodeBusDbContext Db, Actor Actor, Trip Trip)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "EXT", Name = "مكتب الرحلات الخارجية", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "extOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-EXT", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق خارجي", Phone = "01000000099", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "الإسكندرية ← مرسى مطروح", OriginCity = "الإسكندرية", DestinationCity = "مرسى مطروح",
            Date = "2027-01-10", Time = "07:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 0m, OfficeId = office.Id, DurationMinutes = 240, IsExternal = true, ExtRoundTrip = true
        })).Value!;
        return (fx, db, actor, trip);
    }

    [Fact(DisplayName = "التكلفة الفعلية تجمع كل البنود، والمقترح = التكلفة + ٢٥٪ مقرَّبة لأعلى، والباقي = السعر − العربون")]
    public async Task External_Trip_Total_And_Suggested_Price()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));

        var saved = await trips.SaveCostsAsync(actor, trip.Id, driverPay: 500m, supervisorPay: 200m, ct: default,
            extDistanceKm: 300m, extConsumption: 28m, extDieselPrice: 22.5m, extTip: 100m, extCards: 150m,
            extAgentCommission: 250m, extMarginPercent: 25m, extSalePrice: null, extRoundTrip: true,
            extDriverLodging: 400m, extSupervisorLodging: 300m, extParking: 60m, extGates: 120m, extPermits: 0m,
            extWaitHours: 2m, extWaitRate: 75m, extStayNights: 2, extClientName: "نادي أسيوط", extClientPhone: "01001234567",
            extContractNo: "CN-1", extDeposit: 1000m);
        Assert.True(saved.Succeeded, saved.Error);

        var c = await trips.CostsAsync(actor, trip.Id);
        // الوقود المقدَّر = 300 × 28 ÷ 100 × 22.5 = 1,890
        Assert.Equal(1890m, c.FuelEstimate);
        // الإجمالي = 700 أجور + 1890 وقود + 100 إكرامية + 150 كارتات + 250 عمولة
        //          + 1400 مبيت (٤٠٠+٣٠٠) × ليلتين — قاعدة المالك ٢٧ ديسمبر — + 180 رسوم طريق + 150 انتظار
        Assert.Equal(4820m, c.TotalCost);
        // المقترح = 4820 × 1.25 = 6025 ← مقرَّبة لأعلى إلى 6050
        Assert.Equal(6050m, c.SuggestedPrice);
        Assert.Equal(6050m, c.SalePrice);
        Assert.Equal(1000m, c.Deposit);
        Assert.Equal(5050m, c.Remaining);
        Assert.Equal(1230m, c.ExpectedProfit);
        Assert.True(c.RoundTrip);
    }

    [Fact(DisplayName = "سعر البيع المعتمد يتقدّم على المقترح، والهامش يُحفظ مع الرحلة فلا يتغير بأثر رجعي")]
    public async Task Approved_Price_Wins_And_Margin_Is_Stored()
    {
        var (fx, db, actor, trip) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));

        await trips.SaveCostsAsync(actor, trip.Id, 500m, 200m, ct: default,
            extDistanceKm: 100m, extConsumption: 20m, extDieselPrice: 20m, extTip: 0m, extCards: 0m,
            extAgentCommission: 0m, extMarginPercent: 20m, extSalePrice: 2000m);
        var c = await trips.CostsAsync(actor, trip.Id);
        // الوقود = 100 × 20 ÷ 100 × 20 = 400، الإجمالي = 700 + 400 = 1100، المقترح = 1100 × 1.2 = 1320 → 1350
        Assert.Equal(1100m, c.TotalCost);
        Assert.Equal(1350m, c.SuggestedPrice);
        Assert.Equal(2000m, c.SalePrice);
        Assert.Equal(20m, c.MarginPercent);
        Assert.Equal(900m, c.ExpectedProfit);
        var stored = await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id);
        Assert.Equal(20m, stored.ExtMarginPercent);
        Assert.Equal(2000m, stored.ExtSalePrice);
    }
}
