using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// ذمة التذكرة عند البيع (البند ١ + ٦): التذكرة ٣٧٠ المدفوع منها ٢٠٠ تُقيَّد ذمتها ١٧٠ فورًا
/// كسطرين داخل قيد حركة البيع (مدين 1100 / دائن 4010)، فيصير الإيراد ٣٧٠ كاملًا،
/// وسداد المتبقي يقفل 1100 إلى صفر. الاختبار يقفل هذا السلوك فلا يُفقد ولا يتضاعف.
/// </summary>
public class TicketDuePostingTests
{
    [Fact(DisplayName = "تذكرة ٣٧٠ مدفوع ٢٠٠ ⇒ إيراد ٣٧٠ وذمة ١٧٠، والسداد يقفل 1100 إلى صفر")]
    public async Task Due_is_posted_at_sale_and_cleared_on_settlement()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2616", BusType = "VIP", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var driver = new Driver { FullName = "احمد صالح", Phone = "01028548121", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus); db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);
        var bookings = new BookingService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var trip = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا - سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
            Date = "2026-12-25", Time = "08:00", TicketPrice = 370m,
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id, DurationMinutes = 120
        });
        Assert.True(trip.Succeeded, trip.Error);

        var sale = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Value!.Id, SeatNumber = 1, PassengerName = "حمدي احمد", PaidAmount = 200m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var ticket = sale.Value!;
        Assert.Equal(170m, ticket.DueAmount);

        async Task<(decimal Dr, decimal Cr)> Balance(string code)
        {
            var lines = await db.JournalLines.AsNoTracking().Where(l => l.AccountCode == code).ToListAsync();
            return (lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        }

        // عند البيع: الإيراد ٣٧٠ كاملًا (نقدي ٢٠٠ + ذمة ١٧٠)، والذمة ١٧٠ مدينة.
        var rev = await Balance("4010");
        Assert.Equal(370m, rev.Cr);
        var ar = await Balance("1100");
        Assert.Equal(170m, ar.Dr);
        Assert.Equal(0m, ar.Cr);

        // الذمة تُسجَّل كسطرين داخل قيد حركة البيع نفسها (لا قيد منفصل، ولا تسجيل مزدوج).
        var saleEntry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId == ticket.Id.ToString());
        var dueLines = saleEntry.Lines.Where(l => l.AccountCode == "1100").ToList();
        Assert.Single(dueLines);
        Assert.Equal(170m, dueLines[0].Debit);
        Assert.Equal(370m, saleEntry.Lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit));

        // السداد يقفل الذمة إلى صفر (مدين 1100 = دائن 1100).
        var settled = await bookings.SettleAsync(actor, ticket.Id, 170m);
        Assert.True(settled.Succeeded, settled.Error);
        var arAfter = await Balance("1100");
        Assert.Equal(arAfter.Dr, arAfter.Cr);
        var revAfter = await Balance("4010");
        Assert.Equal(370m, revAfter.Cr); // الإيراد لا يتضاعف عند التحصيل
    }

    [Fact(DisplayName = "تذكرة مدفوعة بالكامل لا تُنشئ قيد ذمة")]
    public async Task Fully_paid_ticket_has_no_due_entry()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "2617", BusType = "VIP", SeatCapacity = 50, OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var driver = new Driver { FullName = "سالم علي", Phone = "01028548122", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Buses.Add(bus); db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner2", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);
        var bookings = new BookingService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner2", Role.Owner, "اختبار");

        var trip = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "طهطا - سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
            Date = "2026-12-25", Time = "09:00", TicketPrice = 370m,
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id, DurationMinutes = 120
        });
        Assert.True(trip.Succeeded, trip.Error);
        var sale = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Value!.Id, SeatNumber = 1, PassengerName = "راكب كامل", PaidAmount = 370m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstAsync(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId == sale.Value!.Id.ToString());
        Assert.DoesNotContain(entry.Lines, l => l.AccountCode == "1100");
        Assert.Equal(370m, entry.Lines.Where(l => l.AccountCode == "4010").Sum(l => l.Credit));
    }
}
