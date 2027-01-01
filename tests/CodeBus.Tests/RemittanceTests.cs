using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>التحصيل من الموظفين: يُقيَّد في الخزينة «داخل»، ويُخصم من المستحق عليه، ولا يقبل أكثر من المتبقي ولا مبلغًا صفرًا.</summary>
public class RemittanceTests
{
    [Fact(DisplayName = "تحصيل من موظف: ينقص الرصيد، ويُقيَّد حركة خزينة داخل، ويُرفض الزائد والصفر وموظف بلا تذاكر")]
    public async Task Remit_ReducesBalance_AndPostsCash()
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
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = office.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            Date = "2026-12-21", Time = "14:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = office.Id
        })).Value!;

        var booking = new BookingService(db, fx.Clock, audit);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 1, PassengerName = "كريم", PassengerPhone = "01022422986" }, clerkActor)).Succeeded);
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 2, PassengerName = "حسين", PassengerPhone = "01288526639" }, clerkActor)).Succeeded);

        var staff = await trips.StaffAccountAsync(actor, trip.Id);
        var line = Assert.Single(staff);
        Assert.Equal(740m, line.Balance);
        Assert.Equal(0m, line.Handed);

        Assert.Equal("invalid_amount", (await trips.RemitAsync(actor, new RemitRequest { TripId = trip.Id, UserId = clerk.Id, Amount = 0, CashOfficeId = office.Id })).Code);
        var over = await trips.RemitAsync(actor, new RemitRequest { TripId = trip.Id, UserId = clerk.Id, Cash = 1000m, CashOfficeId = office.Id });
        Assert.False(over.Succeeded);
        Assert.Equal("overpaid", over.Code);
        Assert.Equal("forbidden", (await trips.RemitAsync(clerkActor, new RemitRequest { TripId = trip.Id, UserId = clerk.Id, Amount = 100m, CashOfficeId = office.Id })).Code);

        var ok = await trips.RemitAsync(actor, new RemitRequest { TripId = trip.Id, UserId = clerk.Id, Cash = 300m, Wallet = 200m, Note = "دفعة أولى", CashOfficeId = office.Id });
        Assert.True(ok.Succeeded, ok.Error);

        var after = Assert.Single(await trips.StaffAccountAsync(actor, trip.Id));
        Assert.Equal(500m, after.Handed);
        Assert.Equal(240m, after.Balance);

        var movements = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.TreasuryTransactions.Where(t => t.Category == "تحصيل من موظف"));
        Assert.Equal(2, movements.Count);   // نقدي + محفظة: صف لكل طريقة
        Assert.All(movements, m => Assert.Equal(LedgerDirection.In, m.Direction));
        Assert.Equal(300m, movements.Single(m => m.Method == "cash").Amount);
        Assert.Equal(200m, movements.Single(m => m.Method == "wallet").Amount);
        Assert.Equal(500m, movements.Sum(m => m.Amount));

        // موظف بلا تذاكر في الرحلة لا يُحصَّل منه.
        var other = new AppUser { UserName = "other", FullName = "آخر", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(other);
        await db.SaveChangesAsync();
        Assert.Equal("no_tickets", (await trips.RemitAsync(actor, new RemitRequest { TripId = trip.Id, UserId = other.Id, Amount = 10m, CashOfficeId = office.Id })).Code);
    }

    [Fact(DisplayName = "التحصيل يُقيَّد على الخزنة التي اختارها المستلِم، وسطر التدقيق يذكرها")]
    public async Task Remit_Posts_To_Chosen_Cash_Box()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _f = fx;
        await using var db = await fx.CreateAsync();
        var officeA = new Office { Code = "RA", Name = "مكتب المستلم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var officeB = new Office { Code = "RB", Name = "مكتب آخر", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(officeA, officeB);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, OfficeId = officeA.Id, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk = new AppUser { UserName = "cl", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = officeA.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "own", Role.Owner, "اختبار", officeA.Id);
        var clerkActor = new Actor(clerk.Id, "cl", Role.BookingClerk, "اختبار", officeA.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var booking = new BookingService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(ownerActor, new CreateBusRequest { Number = "B-RM1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = officeA.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(ownerActor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000333", OfficeId = officeA.Id })).Value!;
        var dep = fx.Clock.UtcNow.AddHours(6);
        var trip = (await trips.CreateAsync(ownerActor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = Fmt.ToCairo(dep).ToString("yyyy-MM-dd"), Time = Fmt.ToCairo(dep).ToString("HH:mm"),
            BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 370m, OfficeId = officeA.Id
        })).Value!;
        Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب", PassengerPhone = "01000000222" }, clerkActor)).Succeeded);

        // بلا خزنة: مرفوض (إلزامية)
        Assert.Equal("no_cash_office", (await trips.RemitAsync(ownerActor, new RemitRequest { TripId = trip.Id, UserId = clerk.Id, Amount = 100m })).Code);

        // يختار المستلِم خزنة مكتب آخر → يُقيَّد عليها
        var ok = await trips.RemitAsync(ownerActor, new RemitRequest { TripId = trip.Id, UserId = clerk.Id, Amount = 370m, Method = "نقدي", CashOfficeId = officeB.Id });
        Assert.True(ok.Succeeded, ok.Error);
        var movement = await db.TreasuryTransactions.AsNoTracking().SingleAsync(t => t.Category == "تحصيل من موظف");
        Assert.Equal(officeB.Id, movement.OfficeId);
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "تحصيل من موظف").ToListAsync();
        Assert.Single(log);
        Assert.Contains("مكتب آخر", log[0].Details);
        Assert.Equal("own", log[0].UserName);
    }

    [Fact(DisplayName = "تحويل العهدة بين موظفي المكتب: ينتقل الرصيد، بلا خزينة وبلا قيد، وفي كشف الاثنين")]
    public async Task Employee_Transfer_Moves_Custody_Only()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc));
        await using var _f = fx;
        await using var db = await fx.CreateAsync();
        var officeA = new Office { Code = "TA", Name = "مكتب التحويل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var officeB = new Office { Code = "TB", Name = "مكتب آخر", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(officeA, officeB);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, OfficeId = officeA.Id, CreatedAtUtc = fx.Clock.UtcNow };
        var first = new AppUser { UserName = "morning", FullName = "وردية صباحية", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = officeA.Id, CreatedAtUtc = fx.Clock.UtcNow };
        var second = new AppUser { UserName = "evening", FullName = "وردية مسائية", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = officeA.Id, CreatedAtUtc = fx.Clock.UtcNow };
        var outsider = new AppUser { UserName = "other", FullName = "موظف مكتب آخر", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, OfficeId = officeB.Id, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.AddRange(owner, first, second, outsider);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "ownT", Role.Owner, "اختبار", officeA.Id);

        // عهدة عند الأول: حركة دخل باسمه كحائز
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 500m, Method = "cash",
            Category = "بيع تذكرة", Description = "عهدة أولية", UserId = first.Id, EmployeeId = first.Id, OfficeId = officeA.Id
        });
        await db.SaveChangesAsync();

        var svc = new EmployeeTreasuryService(db, new AuditService(db, fx.Clock), fx.Clock);
        // مكاتب مختلفة: مرفوض
        Assert.Equal("different_office", (await svc.TransferBetweenEmployeesAsync(ownerActor, first.Id, outsider.Id, 100m, "نقدي", null, null)).Code);
        // أكبر من العهدة: مرفوض
        Assert.Equal("over_transfer", (await svc.TransferBetweenEmployeesAsync(ownerActor, first.Id, second.Id, 900m, "نقدي", null, null)).Code);
        // نفس الموظف: مرفوض
        Assert.Equal("same_employee", (await svc.TransferBetweenEmployeesAsync(ownerActor, first.Id, first.Id, 100m, "نقدي", null, null)).Code);

        var ok = await svc.TransferBetweenEmployeesAsync(ownerActor, first.Id, second.Id, 200m, 100m, 0m, null, "تسليم وردية");
        Assert.True(ok.Succeeded, ok.Error);

        var rows = await db.TreasuryTransactions.AsNoTracking().Where(t => t.Category == "تحويل بين الموظفين").ToListAsync();
        Assert.Equal(4, rows.Count);   // نقدي + محفظة: صفّان لكل طريقة
        Assert.Equal(2, rows.Count(r => r.Direction == LedgerDirection.Out));
        Assert.Equal(2, rows.Count(r => r.Direction == LedgerDirection.In));
        Assert.Equal(300m, rows.Where(r => r.Direction == LedgerDirection.Out).Sum(r => r.Amount));
        Assert.All(rows.Where(r => r.Direction == LedgerDirection.In), r => Assert.Equal(second.Id, r.EmployeeId));
        Assert.All(rows, r => Assert.Null(r.OfficeId));   // لا تمسّ خزينة المكتب
        // لا قيد يومية لهما
        var posted = await db.JournalEntries.AsNoTracking().Where(e => e.SourceType == "treasury").Select(e => e.SourceId).ToListAsync();
        Assert.All(rows, r => Assert.DoesNotContain(r.Id.ToString(), posted));
        // كشف الحائزين: الأول نقص 300 والثاني زاد 300
        var holdings = await svc.HoldingsAsync();
        Assert.Equal(200m, holdings.First(h => h.HolderUserId == first.Id).Holding);
        Assert.Equal(300m, holdings.First(h => h.HolderUserId == second.Id).Holding);
        // سطر تدقيق باسم المنفّذ
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "تحويل بين الموظفين").ToListAsync();
        Assert.Single(log);
        Assert.Equal("ownT", log[0].UserName);
    }
}
