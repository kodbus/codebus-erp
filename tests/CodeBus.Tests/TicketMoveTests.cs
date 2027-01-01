using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تغيير موعد الرحلة (قرار المالك ٢٥ ديسمبر): نقل التذكرة إلى رحلة أخرى على نفس الخط،
/// بنفس السعر أو بفرق يُحصَّل، ويُحرَّر المقعد القديم في نفس اللحظة — بلا إلغاء وبلا إعادة شراء وبلا مقعد مزدوج.
/// </summary>
public class TicketMoveTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Office OtherOffice, Actor Clerk,
        Trip TripA, Trip TripB, Trip TripOtherLine, int TicketId, TicketMoveService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "MV", Name = "مكتب النقل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "MV2", Name = "مكتب آخر", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(office, other);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "mvClerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "mvClerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "mvClerk", Role.Owner, "اختبار", office.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-MV1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-MV2", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق", Phone = "01000000611", OfficeId = office.Id })).Value!;
        async Task<Trip> MakeTrip(string line, string date, string time, decimal price, Bus? useBus = null)
        {
            var picked = useBus ?? bus;
            var res = await trips.CreateAsync(mgr, new CreateTripRequest
            {
                LineName = line, OriginCity = line.Split(' ')[0], DestinationCity = "رمسيس",
                Date = date, Time = time, BusNumber = picked.Number, BusId = picked.Id, DriverId = driver.Id,
                TicketPrice = price, OfficeId = office.Id
            });
            Assert.True(res.Succeeded, res.Error);
            return res.Value!;
        }

        var a = await MakeTrip("طهطا ← رمسيس", "2026-12-25", "20:00", 400m);
        var b = await MakeTrip("طهطا ← رمسيس", "2026-12-26", "20:00", 450m);
        var otherLine = await MakeTrip("سوهاج ← رمسيس", "2026-12-26", "14:00", 400m, bus2);

        var booking = new BookingService(db, fx.Clock, audit);
        var sale = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = a.Id, SeatNumber = 9, PassengerName = "راكب النقل", PassengerPhone = "01000000612", PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        return new Fx(fx, db, office, other, actor, a, b, otherLine, sale.Value!.Id, new TicketMoveService(db, audit, fx.Clock));
    }

    [Fact(DisplayName = "نقل إلى رحلة أغلى: يُحصَّل الفرق ٥٠، ويُحرَّر المقعد القديم، والتذكرة الجديدة بنفس الاسم والهاتف")]
    public async Task Move_Collects_Difference_And_Frees_Old_Seat()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var moved = await f.Svc.MoveAsync(f.Clerk, f.TicketId, f.TripB.Id);
        Assert.True(moved.Succeeded, moved.Error);
        var r = moved.Value!;
        Assert.Equal(50m, r.Collected);
        Assert.Equal(9, r.NewSeat);

        // القديمة ملغاة بسبب التغيير (لا حذف)، ومقعدها محرَّر.
        var old = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId);
        Assert.Equal(TicketStatus.Cancelled, old.Status);
        Assert.Contains("تغيير موعد", old.CancelReason);
        Assert.False(await f.Ctx.SeatAllocations.AsNoTracking().AnyAsync(a => a.TicketId == f.TicketId));

        // الجديدة على الرحلة الجديدة، بنفس الاسم والهاتف، والمدفوع = ٤٠٠ + ٥٠.
        var fresh = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.TicketNumber == r.NewNumber);
        Assert.Equal(f.TripB.Id, fresh.TripId);
        Assert.Equal("راكب النقل", fresh.PassengerName);
        Assert.Equal("01000000612", fresh.PassengerPhone);
        Assert.Equal(450m, fresh.PaidAmount);
        Assert.Equal(450m, fresh.Price);
        Assert.True(await f.Ctx.SeatAllocations.AsNoTracking().AnyAsync(a => a.TicketId == fresh.Id && a.SeatNumber == 9));

        // الفرق محصَّل على مكتب التذكرة.
        var collect = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .SingleAsync(m => m.TicketId == fresh.Id && m.Direction == LedgerDirection.In);
        Assert.Equal(50m, collect.Amount);
        Assert.Equal(f.Office.Id, collect.OfficeId);
    }

    [Fact(DisplayName = "لا نقل إلى خط آخر، ولا إلى رحلة انطلق موعدها، ولا إلى الرحلة نفسها")]
    public async Task Move_Refuses_Wrong_Targets()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var wrongLine = await f.Svc.MoveAsync(f.Clerk, f.TicketId, f.TripOtherLine.Id);
        Assert.False(wrongLine.Succeeded, "النقل إلى خط آخر يجب أن يُرفض");
        Assert.Equal("different_line", wrongLine.Code);
        var sameTrip = await f.Svc.MoveAsync(f.Clerk, f.TicketId, f.TripA.Id);
        Assert.False(sameTrip.Succeeded, "النقل إلى نفس الرحلة يجب أن يُرفض");
        Assert.Equal("same_trip", sameTrip.Code);

        var past = await f.Ctx.Trips.FirstAsync(t => t.Id == f.TripB.Id);
        past.DepartureAtUtc = f.Db.Clock.UtcNow.AddHours(-3);
        await f.Ctx.SaveChangesAsync();
        var departed = await f.Svc.MoveAsync(f.Clerk, f.TicketId, f.TripB.Id);
        Assert.False(departed.Succeeded, "النقل إلى رحلة انطلق موعدها يجب أن يُرفض");
        Assert.Equal("new_trip_departed", departed.Code);

        // التذكرة الأصلية كما هي.
        Assert.Equal(TicketStatus.Issued, (await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId)).Status);
    }

    [Fact(DisplayName = "المقعد نفسه مشغول في الرحلة الجديدة: يُعطى أول مقعد فارغ ولا يتكرر مقعدان")]
    public async Task Move_Takes_Another_Seat_When_Original_Is_Taken()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var booking = new BookingService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock));
        var blocker = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.TripB.Id, SeatNumber = 9, PassengerName = "راكب آخر", PassengerPhone = "01000000613", PaidCash = 450m
        }, f.Clerk);
        Assert.True(blocker.Succeeded, blocker.Error);

        var moved = await f.Svc.MoveAsync(f.Clerk, f.TicketId, f.TripB.Id);
        Assert.True(moved.Succeeded, moved.Error);
        Assert.NotEqual(9, moved.Value!.NewSeat);

        var seats = await f.Ctx.SeatAllocations.AsNoTracking().Where(a => a.TripId == f.TripB.Id)
            .Select(a => a.SeatNumber).ToListAsync();
        Assert.Equal(seats.Count, seats.Distinct().Count());   // لا مقعد مزدوج
    }
}
