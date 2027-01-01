using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل عيب «تذاكر الصيانة الفارغة» (أمر المالك ٢٨ ديسمبر):
/// التذكرة الملغاة (المخفية) لا تُحسب مفتوحة في صفحة «اليوم» ولا تظهر في صفحة «تذاكر الصيانة»،
/// والمصدر واحد للصفحتين، والتذكرة المخفية تبقى في القاعدة ولا تُمحى.
/// </summary>
public class MaintTicketsHiddenTests
{
    [Fact(DisplayName = "التذكرة المخفية لا تُعدّ مفتوحة، والمصدر واحد للصفحتين، والمخفية تبقى في القاعدة")]
    public async Task Hidden_Ticket_Is_Not_Open_And_Stays_In_Database()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 16, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "HT1", Name = "مكتب الإخفاء", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerHT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerHT", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "HT-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;

        db.MaintenanceTickets.Add(new MaintenanceTicket
        {
            BusId = bus.Id, OfficeId = office.Id, Number = "HT-OPEN", FaultType = "فرامل",
            Status = MaintenanceTicketStatus.Open, OpenedAtUtc = fx.Clock.UtcNow
        });
        db.MaintenanceTickets.Add(new MaintenanceTicket
        {
            BusId = bus.Id, OfficeId = office.Id, Number = "HT-HIDDEN", FaultType = "إضاءة",
            Status = MaintenanceTicketStatus.Open, OpenedAtUtc = fx.Clock.UtcNow,
            HiddenAtUtc = fx.Clock.UtcNow
        });
        await db.SaveChangesAsync();

        var svc = new MaintenanceTicketService(db, fx.Clock, audit);
        var open = await svc.OpenTicketsAsync(actor, new[] { bus.Id });
        Assert.Single(open);
        Assert.Equal("HT-OPEN", open[0].Number);

        var listed = await svc.ListAsync(actor);
        Assert.Single(listed);
        Assert.Equal("HT-OPEN", listed[0].Number);

        // المخفية لم تُمحَ من القاعدة
        Assert.Equal(2, await db.MaintenanceTickets.CountAsync(t => t.BusId == bus.Id));
    }
}
