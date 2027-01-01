using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بحث التذاكر وتعديل بيانات الراكب.</summary>
public class TicketSearchTests
{
    private static async Task<(CodeBus.Core.Data.CodeBusDbContext db, TestDb fixture, BookingService svc, int tripId, int ticketId)> SeedAsync()
    {
        var fixture = new TestDb();
        var db = await fixture.CreateAsync();
        var now = fixture.Clock.UtcNow;
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser
        {
            UserName = "owner", FullName = "المالك", PasswordHash = CodeBus.Core.Security.PasswordHasher.Hash("TestPass@2026"),
            Role = Role.Owner, IsActive = true, CreatedAtUtc = now
        };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "mxpx1t7ahtjh2", LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
            DepartureAtUtc = now.AddHours(5), ArrivalAtUtc = now.AddHours(8), BusNumber = "2616", SeatCapacity = 50,
            TicketPrice = 370m, Status = TripStatus.Scheduled, CreatedAtUtc = now, CreatedByUserId = owner.Id,
            OfficeId = office.Id
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var ticket = new Ticket
        {
            TicketNumber = "S-mxpx1t7ahtjh2-1-mxwkge8zuxmw", TripId = trip.Id, SeatNumber = 1, PassengerName = "حجاج",
            PassengerPhone = "01098558440", Price = 370m, Status = TicketStatus.Issued, IssuedAtUtc = now,
            IssuedByUserId = owner.Id, OfficeId = office.Id
        };
        var cancelled = new Ticket
        {
            TicketNumber = "S-mxpx1t7ahtjh2-2-mxw8s7sjukh2", TripId = trip.Id, SeatNumber = 2, PassengerName = "محمد سعد",
            PassengerPhone = "01000000002", Price = 370m, Status = TicketStatus.Cancelled, IssuedAtUtc = now,
            IssuedByUserId = owner.Id, OfficeId = office.Id
        };
        db.Tickets.AddRange(ticket, cancelled);
        await db.SaveChangesAsync();
        var svc = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        return (db, fixture, svc, trip.Id, ticket.Id);
    }

    [Fact(DisplayName = "البحث في التذاكر بالرقم والاسم والهاتف وكود الرحلة")]
    public async Task Search_FindsByNumberNamePhoneTrip()
    {
        var (db, fixture, svc, _, _) = await SeedAsync();
        await using var _db = db;
        await using var _f = fixture;

        Assert.Single(await svc.FindTicketsAsync("mxwkge8zuxmw", null));
        Assert.Single(await svc.FindTicketsAsync("حجاج", null));
        Assert.Single(await svc.FindTicketsAsync("01098558440", null));
        Assert.Equal(2, (await svc.FindTicketsAsync("mxpx1t7ahtjh2", null)).Count);
        Assert.Empty(await svc.FindTicketsAsync("لا يوجد", null));
    }

    [Fact(DisplayName = "تعديل بيانات الراكب يُحدّث التذكرة ويكتب في سجل التدقيق، ويُرفض على تذكرة ملغاة")]
    public async Task Edit_UpdatesTicketAndAudits()
    {
        var (db, fixture, svc, _, ticketId) = await SeedAsync();
        await using var _db = db;
        await using var _f = fixture;
        var actor = new Actor(1, "owner", Role.Owner, "اختبار");

        var ok = await svc.UpdatePassengerAsync(ticketId, "حسين علي", "01099998888", actor);
        Assert.True(ok.Succeeded, ok.Error);
        var saved = await svc.FindTicketAsync(ticketId);
        Assert.Equal("حسين علي", saved!.PassengerName);
        Assert.Equal("01099998888", saved.PassengerPhone);
        Assert.Contains(db.AuditLogs, a => a.Action == "تعديل بيانات راكب");

        var cancelled = await svc.FindTicketsAsync("محمد سعد", null);
        var rejected = await svc.UpdatePassengerAsync(cancelled[0].Ticket.Id, "اسم آخر", null, actor);
        Assert.False(rejected.Succeeded);
    }
}
