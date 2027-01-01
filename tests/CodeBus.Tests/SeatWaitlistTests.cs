using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قائمة انتظار المقاعد (قرار المالك ٢٥ ديسمبر): ترتيب الأسبقية، بلا تكرار لنفس الرقم،
/// وعرض أول مقعد متحرِّر، والإلغاء يبقى في السجل بسبب — لا حذف.
/// </summary>
public class SeatWaitlistTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Office Other, Actor Clerk, Trip Trip, SeatWaitlistService Svc);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "WL", Name = "مكتب الانتظار", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "WL2", Name = "مكتب آخر", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(office, other);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "wlClerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "wlClerk", Role.BookingClerk, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var mgr = new Actor(clerk.Id, "wlClerk", Role.Owner, "اختبار", office.Id);
        var bus = (await fleet.CreateBusAsync(mgr, new CreateBusRequest { Number = "B-WL1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgr, new CreateDriverRequest { FullName = "سائق", Phone = "01000000901", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(mgr, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-26", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        })).Value!;
        return new Fx(fx, db, office, other, actor, trip, new SeatWaitlistService(db, audit, fx.Clock));
    }

    [Fact(DisplayName = "الترتيب بأسبقية التسجيل، ونفس الرقم لا يُكرَّر على الرحلة")]
    public async Task Adds_In_Order_And_Rejects_Duplicate()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var a = await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "سالم الأول", "01000000911", 1, null);
        var b = await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "هاني الثاني", "01000000912", 2, "مع أطفال");
        Assert.True(a.Succeeded, a.Error);
        Assert.True(b.Succeeded, b.Error);

        var dup = await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "سالم الأول", "01000000911", 1, null);
        Assert.False(dup.Succeeded);
        Assert.Equal("duplicate", dup.Code);

        var list = await f.Svc.ListAsync(f.Trip.Id);
        Assert.Equal(2, list.Count);
        Assert.Equal("سالم الأول", list[0].PassengerName);
        Assert.Equal(2, list[1].Seats);
        Assert.Equal(2, await f.Svc.WaitingCountAsync(f.Trip.Id));
    }

    [Fact(DisplayName = "بيانات ناقصة تُرفض: الاسم والرقم وعدد المقاعد")]
    public async Task Validates_Input()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        Assert.Equal("invalid_name", (await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "أ", "01000000913", 1, null)).Code);
        Assert.Equal("invalid_phone", (await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب سليم", "123", 1, null)).Code);
        Assert.Equal("invalid_seats", (await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب سليم", "01000000913", 0, null)).Code);
        Assert.Equal("invalid_seats", (await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب سليم", "01000000913", 11, null)).Code);
    }

    [Fact(DisplayName = "عرض المقعد: يُسجَّل المقعد والتاريخ، ويُرفض المقعد المشغول")]
    public async Task Offer_Records_Seat_And_Rejects_Taken()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var added = await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب منتظر", "01000000914", 1, null);
        var row = added.Value!;

        await f.Ctx.SeatAllocations.AddAsync(new SeatAllocation
        {
            TripId = f.Trip.Id, SeatNumber = 7, TicketId = 0, CreatedAtUtc = f.Db.Clock.UtcNow
        });
        await f.Ctx.SaveChangesAsync();

        var taken = await f.Svc.OfferAsync(f.Clerk, row.Id, 7);
        Assert.False(taken.Succeeded);
        Assert.Equal("seat_taken", taken.Code);

        var ok = await f.Svc.OfferAsync(f.Clerk, row.Id, 8);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal("offered", ok.Value!.Status);
        Assert.Equal(8, ok.Value.OfferedSeat);
        Assert.NotNull(ok.Value.OfferedAtUtc);

        // لا عرض ثانٍ على سطر معروض
        Assert.Equal("invalid_status", (await f.Svc.OfferAsync(f.Clerk, row.Id, 9)).Code);
    }

    [Fact(DisplayName = "الإلغاء يبقي السطر في السجل بسبب، ويخرج من عدّاد الانتظار")]
    public async Task Cancel_Keeps_Row_With_Reason()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var added = await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب ملغى", "01000000915", 1, null);
        var cancel = await f.Svc.CancelAsync(f.Clerk, added.Value!.Id, "حجز في رحلة أخرى");
        Assert.True(cancel.Succeeded, cancel.Error);

        var list = await f.Svc.ListAsync(f.Trip.Id);
        Assert.Single(list);
        Assert.Equal("cancelled", list[0].Status);
        Assert.Equal("حجز في رحلة أخرى", list[0].CloseReason);
        Assert.Equal(0, await f.Svc.WaitingCountAsync(f.Trip.Id));
        Assert.Equal("invalid_status", (await f.Svc.CancelAsync(f.Clerk, list[0].Id, null)).Code);
    }

    [Fact(DisplayName = "لا قائمة انتظار على رحلة ملغاة أو منطلقة")]
    public async Task Rejects_Closed_Trips()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        await f.Ctx.Database.ExecuteSqlRawAsync("UPDATE \"Trips\" SET \"Status\" = {0} WHERE \"Id\" = {1}",
            (int)TripStatus.Cancelled, f.Trip.Id);
        Assert.Equal("trip_closed", (await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب", "01000000916", 1, null)).Code);

        await f.Ctx.Database.ExecuteSqlRawAsync("UPDATE \"Trips\" SET \"Status\" = {0} WHERE \"Id\" = {1}",
            (int)TripStatus.Scheduled, f.Trip.Id);
        await f.Ctx.Database.ExecuteSqlRawAsync("UPDATE \"Trips\" SET \"DepartureAtUtc\" = {0} WHERE \"Id\" = {1}",
            "2026-12-20T18:00:00", f.Trip.Id);
        Assert.Equal("trip_departed", (await f.Svc.AddAsync(f.Clerk, f.Trip.Id, "راكب", "01000000916", 1, null)).Code);
    }
}
