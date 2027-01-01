using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بند ٩: بحث شامل برقم التذكرة أو اسم الراكب أو الموبايل من مربع واحد.</summary>
public class GlobalSearchTests
{
    private static async Task<(TestDb f, CodeBus.Core.Data.CodeBusDbContext db, GlobalSearchService svc)> SetupAsync()
    {
        var f = new TestDb();
        var db = await f.CreateAsync();
        await Fixtures.SeedAsync(db, f, capacity: 20, price: 150m);
        return (f, db, new GlobalSearchService(db));
    }

    [Fact(DisplayName = "البحث بالموبايل يجد التذكرة والعميل")]
    public async Task Finds_By_Phone()
    {
        var (f, db, svc) = await SetupAsync();
        await using var _f = f; await using var _d = db;

        var trip = await db.Trips.FirstAsync();
        var office = await db.Offices.FirstAsync();
        db.Tickets.Add(new CodeBus.Core.Domain.Ticket
        {
            TicketNumber = "T-20261226-TEST01", TripId = trip.Id, SeatNumber = 5,
            PassengerName = "سيد التستاوي", PassengerPhone = "01001234567",
            Price = 150m, PaidAmount = 150m, Status = CodeBus.Core.Domain.TicketStatus.Issued,
            IssuedAtUtc = f.Clock.UtcNow, IssuedByUserId = 1, OfficeId = office.Id
        });
        await db.SaveChangesAsync();

        var r = await svc.SearchAsync("01001234567");
        Assert.Single(r.Tickets);
        Assert.Equal("سيد التستاوي", r.Tickets[0].Passenger);
    }

    [Fact(DisplayName = "البحث باسم الراكب وبالجزء من الاسم يعمل")]
    public async Task Finds_By_Name_Partial()
    {
        var (f, db, svc) = await SetupAsync();
        await using var _f = f; await using var _d = db;
        var trip = await db.Trips.FirstAsync();
        var office = await db.Offices.FirstAsync();
        db.Tickets.Add(new CodeBus.Core.Domain.Ticket
        {
            TicketNumber = "T-20261226-TEST02", TripId = trip.Id, SeatNumber = 6,
            PassengerName = "محمود الكودي", PassengerPhone = "01112223334",
            Price = 150m, PaidAmount = 150m, Status = CodeBus.Core.Domain.TicketStatus.Issued,
            IssuedAtUtc = f.Clock.UtcNow, IssuedByUserId = 1, OfficeId = office.Id
        });
        await db.SaveChangesAsync();

        Assert.Single((await svc.SearchAsync("الكودي")).Tickets);
        Assert.Single((await svc.SearchAsync("TEST02")).Tickets);
    }

    [Fact(DisplayName = "الأرقام العربية والهندية تُطبَّع فيجد الرقم المكتوب بها")]
    public async Task Normalizes_Arabic_Digits()
    {
        var (f, db, svc) = await SetupAsync();
        await using var _f = f; await using var _d = db;
        var trip = await db.Trips.FirstAsync();
        var office = await db.Offices.FirstAsync();
        db.Tickets.Add(new CodeBus.Core.Domain.Ticket
        {
            TicketNumber = "T-20261226-TEST03", TripId = trip.Id, SeatNumber = 7,
            PassengerName = "راكب أرقام", PassengerPhone = "01555666777",
            Price = 150m, PaidAmount = 150m, Status = CodeBus.Core.Domain.TicketStatus.Issued,
            IssuedAtUtc = f.Clock.UtcNow, IssuedByUserId = 1, OfficeId = office.Id
        });
        await db.SaveChangesAsync();

        Assert.Single((await svc.SearchAsync("٠١٥٥٥٦٦٦٧٧٧")).Tickets);
    }

    [Fact(DisplayName = "أقل من حرفين لا يبحث، والبحث الغائب لا يرمي")]
    public async Task Short_Query_Returns_Empty()
    {
        var (f, db, svc) = await SetupAsync();
        await using var _f = f; await using var _d = db;
        Assert.Equal(0, (await svc.SearchAsync("م")).Total);
        Assert.Equal(0, (await svc.SearchAsync(null)).Total);
    }
}
