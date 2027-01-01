using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تكاليف الرحلة وحساب الموظفين: الأجور تُحفظ، والوقود والمصروفات تُجمع، والصافي = المحصّل − التكاليف، والأسماء لا تظهر.</summary>
public class TripCostsTests
{
    [Fact(DisplayName = "تكاليف الرحلة: أجور + وقود + مصروفات = إجمالي، والصافي صحيح، وحساب الموظفين بالأدوار فقط")]
    public async Task Costs_AndStaffAccount()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var clerkActor = new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);

        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = office.Id })).Value!;
        var trips = new TripService(db, fx.Clock, audit);
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-21", Time = "14:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;

        var booking = new BookingService(db, fx.Clock, audit);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 1, PassengerName = "كريم", PassengerPhone = "01022422986" }, clerkActor)).Succeeded);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 2, PassengerName = "حسين", PassengerPhone = "01288526639" }, clerkActor)).Succeeded);

        // وقود الرحلة ومصروف عليها.
        Assert.True((await fleet.SaveFuelAsync(actor, 0, new FuelRequest { BusId = bus.Id, Date = "2026-12-21", Litres = 50m, Cost = 750m, TripId = trip.Id })).Succeeded);
        db.Expenses.Add(new Expense
        {
            OfficeId = office.Id, Category = "غسيل", Amount = 100m, OccurredAtUtc = fx.Clock.UtcNow,
            TripId = trip.Id, ReferenceNumber = "E1", UserId = owner.Id
        });
        await db.SaveChangesAsync();

        // حفظ الأجور: سائق ٣٠٠ + مشرف ١٠٠.
        Assert.True((await trips.SaveCostsAsync(actor, trip.Id, 300m, 100m)).Succeeded);
        Assert.Equal("invalid_amount", (await trips.SaveCostsAsync(actor, trip.Id, -5m, 0m)).Code);
        Assert.Equal("forbidden", (await trips.SaveCostsAsync(clerkActor, trip.Id, 10m, 0m)).Code);

        var costs = await trips.CostsAsync(actor, trip.Id);
        Assert.Equal(300m, costs.DriverPay);
        Assert.Equal(100m, costs.SupervisorPay);
        Assert.Equal(750m, costs.FuelCost);
        Assert.Equal(100m, costs.OtherCost);
        Assert.Equal(1250m, costs.TotalCost);
        Assert.Equal(740m, costs.Revenue);
        Assert.Equal(-510m, costs.Net);

        // حساب الموظفين: دور فقط بلا اسم أو بريد.
        var staff = await trips.StaffAccountAsync(actor, trip.Id);
        var line = Assert.Single(staff);
        Assert.Equal("موظف حجز", line.Role);
        Assert.Equal(2, line.Tickets);
        Assert.Equal(740m, line.Due);
        Assert.Equal(740m, line.Collected);
        // «الرصيد عليه» = المستحق − ما سلّمه للمكتب (لم يسلّم شيئًا بعد)، و«لم يقبضه» = المستحق − المحصَّل.
        Assert.Equal(740m, line.Balance);
        Assert.Equal(0m, line.Handed);
        Assert.Equal(0m, line.NotCollected);
        Assert.DoesNotContain("clerk", line.Role);
        Assert.DoesNotContain("@", line.Role);
    }

    [Fact(DisplayName = "تكلفة الرحلة الخارجية: استهلاك من آخر تعبئتين، سعر اللتر، الوقود المقدَّر، التكلفة الفعلية وتكلفة الكيلومتر")]
    public async Task ExternalTrip_ActualCost()
    {
        var fx = new TestDb(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "900", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سالم محمد", Phone = "01111110009", OfficeId = office.Id })).Value!;
        var trips = new TripService(db, fx.Clock, audit);
        var created = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "القاهرة ← مرسى مطروح", OriginCity = "القاهرة", DestinationCity = "مرسى مطروح",
            Date = "2026-12-22", Time = "06:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 500m, OfficeId = office.Id, IsExternal = true
        });
        Assert.True(created.Succeeded, created.Error);
        var trip = created.Value!;

        // تعبئتان بقراءة عداد: ٤٠ لترًا عند ١٠٠٠ كم، ثم ٥٠ لترًا عند ١٥٠٠ كم ← الاستهلاك ١٠ لتر/١٠٠كم وسعر اللتر ٢٢٫٥
        db.FuelLogs.Add(new FuelLog { BusId = bus.Id, OfficeId = office.Id, Date = fx.Clock.UtcNow.AddDays(-3), Litres = 40m, Cost = 900m, OdometerKm = 1000, CreatedAtUtc = fx.Clock.UtcNow, UserId = owner.Id });
        db.FuelLogs.Add(new FuelLog { BusId = bus.Id, OfficeId = office.Id, Date = fx.Clock.UtcNow.AddDays(-1), Litres = 50m, Cost = 1125m, OdometerKm = 1500, CreatedAtUtc = fx.Clock.UtcNow, UserId = owner.Id });
        await db.SaveChangesAsync();

        Assert.True((await trips.SaveCostsAsync(actor, trip.Id, 300m, 0m, default,
            extDistanceKm: 400m, extTip: 50m, extCards: 20m)).Succeeded);

        var c = await trips.CostsAsync(actor, trip.Id);
        Assert.True(c.ConsumptionAuto);
        Assert.Equal(10m, c.ConsumptionL100);
        Assert.Equal(22.5m, c.DieselPrice);
        Assert.Equal(900m, c.FuelEstimate);              // 400 × 10 ÷ 100 × 22.5
        Assert.False(c.FuelFromFills);                    // لا تعبئات على الرحلة نفسها
        Assert.Equal(1270m, c.TotalCost);                 // 300 أجرة + 900 وقود + 50 إكرامية + 20 كارتات
        Assert.Equal(3.18m, c.CostPerKm);
    }
}
