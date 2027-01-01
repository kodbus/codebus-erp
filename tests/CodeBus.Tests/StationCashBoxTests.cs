using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٤ ديسمبر: «الخزنة تتغيّر تلقائيًا إلى خزنة مكتب محطة الصعود».
/// الاختبار المقفل: حجز بمحطة صعود مكتبها غير مكتب الرحلة ← الخزنة ومكتب الحركة والقيد كلها على مكتب المحطة.
/// </summary>
public class StationCashBoxTests
{
    [Fact(DisplayName = "محطة صعود من مكتب آخر: الخزنة ومكتب الحركة والقيد على مكتب المحطة لا مكتب الرحلة")]
    public async Task Boarding_station_office_drives_the_box_and_the_posting()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        var db = await fx.CreateAsync();
        await using var _db = db;
        var tripOffice = new Office { Code = "TA", Name = "مكتب الرحلة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var stationOffice = new Office { Code = "TB", Name = "مكتب المحطة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(tripOffice, stationOffice);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "scOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        var station = new Station { Name = "محطة مكتب ب", Governorate = "سوهاج", OfficeId = stationOffice.Id, IsActive = true };
        db.Stations.Add(station);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "scOwner", Role.Owner, "اختبار");
        await new AccountService(db, fx.Clock).SeedAsync(actor);
        var audit = new AuditService(db, fx.Clock);
        var boxes = new CashBoxService(db, fx.Clock, audit);
        var tripBox = (await boxes.CreateAsync(actor, tripOffice.Id, "خزنة مكتب الرحلة", 0m, null, default)).Value!;
        var stationBox = (await boxes.CreateAsync(actor, stationOffice.Id, "خزنة مكتب المحطة", 0m, null, default)).Value!;

        var lines = (await boxes.ListAsync(null, false, default))
            .Select(b => new CashBoxService.CashBoxLine(b.Box, b.Opening, b.In, b.Out)).ToList();
        // الخزنة الافتراضية لمحطة الصعود = خزنة مكتب المحطة.
        Assert.Equal(stationBox.Id, CashBoxService.BoxForOffice(lines, station.OfficeId));
        Assert.Equal(tripBox.Id, CashBoxService.BoxForOffice(lines, tripOffice.Id));
        Assert.Null(CashBoxService.BoxForOffice(lines, null)); // محطة بلا مكتب → يبقى افتراضي مكتب الرحلة

        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "SC-BUS", SeatCapacity = 20, BusType = "مكيفة", OfficeId = tripOffice.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000077", OfficeId = tripOffice.Id })).Value!;
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "سوهاج ← رمسيس", OriginCity = "سوهاج", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 370m, OfficeId = tripOffice.Id
        })).Value!;

        var booking = new BookingService(db, fx.Clock, audit);
        var r = await booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب المحطة", PaidCash = 370m,
            BoardStationId = station.Id, CashBoxId = stationBox.Id
        }, actor);
        Assert.True(r.Succeeded, r.Error);
        var ticket = r.Value!;
        // قرار المالك ٢٥ ديسمبر: التذكرة والمال معًا على مكتب المحطة — التذكرة تظهر في تقارير مكتب جسر السويس
        // لا في تقارير مكتب الرحلة. (كان السطر سابقًا: Assert.Equal(tripOffice.Id, ticket.OfficeId) — تغيّر بقرار المالك.)
        Assert.Equal(stationOffice.Id, ticket.OfficeId);

        var movement = await db.TreasuryTransactions.AsNoTracking().FirstAsync(t => t.TicketId == ticket.Id);
        Assert.Equal(stationOffice.Id, movement.OfficeId);   // المال على مكتب المحطة
        Assert.Equal(stationBox.Id, movement.CashBoxId);     // وفي خزنة المحطة

        var entry = await db.JournalEntries.AsNoTracking().FirstAsync(e => e.SourceType == "treasury" && e.SourceId == movement.Id.ToString());
        var linesOfEntry = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Contains(linesOfEntry, l => l.AccountCode == AccountingService.OfficeCashCode(stationOffice.Id) && l.Debit == 370m);
        Assert.DoesNotContain(linesOfEntry, l => l.AccountCode == AccountingService.OfficeCashCode(tripOffice.Id));
        Assert.Equal(370m, linesOfEntry.Sum(l => l.Debit));
        Assert.Equal(370m, linesOfEntry.Sum(l => l.Credit));
    }
}
