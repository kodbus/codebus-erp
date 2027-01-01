using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// لوحة حركة تشغيل اليوم (طلب المالك ٢٤ ديسمبر): مؤشرات صحيحة، وتمييز الرحلات بلا مركبة/سائق
/// والتي تحتاج قرارًا، وإشغال ومبيعات كل رحلة.
/// </summary>
public class OperationsBoardTests
{
    [Fact(DisplayName = "اللوحة: مؤشرات اليوم ورحلاته، وتمييز ما بلا مركبة أو سائق وما يحتاج قرارًا")]
    public async Task Board_Shows_Today_Indicators_And_Rows()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OP", Name = "مكتب التشغيل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerOP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerOP", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "B-OP1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق اللوحة", Phone = "01000000555", OfficeId = office.Id })).Value!;

        // رحلة كاملة الطاقم اليوم
        var fullResult = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd"), Time = "20:00",
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 400m, OfficeId = office.Id
        });
        Assert.True(fullResult.Succeeded, fullResult.Error);
        var full = fullResult.Value!;
        // رحلة بلا مركبة ولا سائق
        var bareResult = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "سوهاج ← القاهرة", OriginCity = "سوهاج", DestinationCity = "القاهرة",
            Date = Fmt.ToCairo(fx.Clock.UtcNow).ToString("yyyy-MM-dd"), Time = "09:00",
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 370m, OfficeId = office.Id
        });
        Assert.True(bareResult.Succeeded, bareResult.Error);
        var bare = bareResult.Value!;

        // نحاكي رحلة فقدت سائقها (استيراد/حذف سائق) ليتضح مؤشر «بلا مركبة أو سائق»
        var bareDb = await db.Trips.FirstAsync(t => t.Id == bare.Id);
        bareDb.DriverId = null;
        await db.SaveChangesAsync();

        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = full.Id, Count = 2, SeatNumber = 1, PassengerName = "راكب لوحة", PassengerPhone = "01000000666",
            PaidCash = 800m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        var svc = new OperationsService(db, trips, fx.Clock);
        var board = await svc.TodayAsync(actor, null);

        Assert.Equal(2, board.Indicators.Trips);
        Assert.Equal(1, board.Indicators.MissingCrew);
        Assert.True(board.Indicators.NeedsDecision >= 1);
        Assert.Equal(2, board.Indicators.Tickets);
        Assert.Equal(800m, board.Indicators.Sales);
        // البند ٦٢: إشغال اليوم = المبيع ÷ سعة رحلات اليوم.
        Assert.Equal(2, board.Indicators.SeatsSold);
        Assert.Equal(80, board.Indicators.SeatsCapacity);
        Assert.Equal(3, board.Indicators.OccupancyPercent);

        var fullRow = board.Rows.Single(r => r.Id == full.Id);
        Assert.Equal(2, fullRow.Sold);
        Assert.Equal(40, fullRow.Capacity);
        Assert.Equal("سائق اللوحة", fullRow.DriverName);
        Assert.False(fullRow.MissingCrew);
        Assert.Equal(800m, fullRow.Sales);

        var bareRow = board.Rows.Single(r => r.Id == bare.Id);
        Assert.True(bareRow.MissingCrew);
        Assert.True(bareRow.NeedsDecision);
        Assert.Null(bareRow.DriverName);
    }
}
