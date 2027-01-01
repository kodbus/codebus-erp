using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بند ١٠: لوحة مقارنة المكاتب أسبوعيًا — الأرقام من التذاكر المسجّلة فقط.</summary>
public class OfficeComparisonTests
{
    [Fact(DisplayName = "الأسبوع الحالي مقابل السابق: تذاكر وإيراد وإلغاءات وفرق ونسبة")]
    public async Task Compares_Two_Weeks()
    {
        var f = new TestDb(new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc)); // السبت ٢٦ ديسمبر
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, f, capacity: 40, price: 100m);
        var officeA = await db.Offices.FirstAsync(o => o.Id == ids.OfficeId);
        var officeB = await db.Offices.FirstAsync(o => o.Id == ids.Office2Id);
        var trip = await db.Trips.FirstAsync(t => t.Id == ids.TripId);

        var seat = 0;
        void AddTicket(int officeId, DateTime utc, decimal price, TicketStatus status, string number)
            => db.Tickets.Add(new Ticket
            {
                TicketNumber = number, TripId = trip.Id, SeatNumber = ++seat, PassengerName = "راكب",
                PassengerPhone = "01000000000", Price = price, PaidAmount = price, Status = status,
                IssuedAtUtc = utc, IssuedByUserId = 1, OfficeId = officeId
            });

        // هذا الأسبوع (٢٦ ديسمبر و٢٠ ديسمبر داخل آخر ٧ أيام؟ لا: الأسبوع = ٢٠→٢٦ ديسمبر)
        AddTicket(officeA.Id, new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc), 100m, TicketStatus.Issued, "T1");
        AddTicket(officeA.Id, new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc), 150m, TicketStatus.Issued, "T2");
        AddTicket(officeA.Id, new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Utc), 150m, TicketStatus.Cancelled, "T3");
        // الأسبوع السابق (١٣→١٩ ديسمبر)
        AddTicket(officeA.Id, new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc), 100m, TicketStatus.Issued, "T4");
        AddTicket(officeB.Id, new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc), 200m, TicketStatus.Issued, "T5");
        await db.SaveChangesAsync();

        var svc = new OfficeComparisonService(db, f.Clock);
        var board = await svc.BuildAsync();

        var a = board.Rows.Single(r => r.OfficeId == officeA.Id);
        Assert.Equal(2, a.Tickets);
        Assert.Equal(250m, a.Revenue);
        Assert.Equal(1, a.Cancelled);
        Assert.Equal(1, a.PrevTickets);
        Assert.Equal(100m, a.PrevRevenue);
        Assert.Equal(1, a.TicketDelta);
        Assert.Equal(150m, a.RevenueDelta);
        Assert.Equal(150.0, a.RevenuePercent);

        var b = board.Rows.Single(r => r.OfficeId == officeB.Id);
        Assert.Equal(0, b.Tickets);
        Assert.Equal(1, b.PrevTickets);
        Assert.Equal(-100.0, b.RevenuePercent);

        Assert.Equal(2, board.TotalTickets);
        Assert.Equal(250m, board.TotalRevenue);
    }

    [Fact(DisplayName = "التذكرة الملغاة لا تُحسب إيرادًا ولا تذكرة سارية")]
    public async Task Cancelled_Is_Not_Revenue()
    {
        var f = new TestDb(new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc));
        await using var _f = f;
        await using var db = await f.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, f, capacity: 40, price: 100m);
        var office = await db.Offices.FirstAsync(o => o.Id == ids.OfficeId);
        var trip = await db.Trips.FirstAsync(t => t.Id == ids.TripId);
        db.Tickets.Add(new Ticket
        {
            TicketNumber = "TX", TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب", PassengerPhone = "01000000001",
            Price = 300m, PaidAmount = 300m, Status = TicketStatus.Cancelled,
            IssuedAtUtc = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc), IssuedByUserId = 1, OfficeId = office.Id
        });
        await db.SaveChangesAsync();

        var board = await new OfficeComparisonService(db, f.Clock).BuildAsync();
        var row = board.Rows.Single(r => r.OfficeId == office.Id);
        Assert.Equal(0, row.Tickets);
        Assert.Equal(0m, row.Revenue);
        Assert.Equal(1, row.Cancelled);
    }
}
