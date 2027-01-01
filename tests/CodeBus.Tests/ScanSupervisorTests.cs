using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// عطل ٢٦ ديسمبر: المشرف لم يجد تذكرة رحلة مسندة إليه في شاشة الماسح، لأن البحث كان مقصورًا على مكتب التذكرة.
/// القاعدة المقفولة: المشرف يجد تذكرة رحلة مسندة إلى سجل مشرفه، ولا يجد تذكرة رحلة غيره.
/// </summary>
public class ScanSupervisorTests
{
    private static async Task<(TestDb T, CodeBusDbContext Db, Actor Supervisor, Actor Owner, string MyTicket, string OtherTicket)> Setup()
    {
        var t = new TestDb();
        var db = await t.CreateAsync();
        var office = new Office { Name = "مكتب اختبار", Code = "T1", IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        var otherOffice = new Office { Name = "مكتب آخر", Code = "T2", IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Offices.AddRange(office, otherOffice);
        await db.SaveChangesAsync();

        var supA = new Supervisor { FullName = "مشرف أ", Phone = "01000000021", OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        var supB = new Supervisor { FullName = "مشرف ب", Phone = "01000000022", OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Supervisors.AddRange(supA, supB);
        var userA = new AppUser { UserName = "scan-sup-a", FullName = "مشرف أ", Role = Role.Supervisor, OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Users.Add(userA);
        await db.SaveChangesAsync();
        supA.UserId = userA.Id;
        await db.SaveChangesAsync();

        Trip NewTrip(int supId, int officeId, string code) => new()
        {
            Code = code, LineName = "خط", OriginCity = "القاهرة", DestinationCity = "أسيوط",
            DepartureAtUtc = t.Clock.UtcNow.AddDays(1), SeatCapacity = 10, TicketPrice = 10,
            Status = TripStatus.Scheduled, OfficeId = officeId, SupervisorId = supId, CreatedAtUtc = t.Clock.UtcNow
        };
        var tripMine = NewTrip(supA.Id, otherOffice.Id, "R-MINE");
        var tripOther = NewTrip(supB.Id, otherOffice.Id, "R-OTHER");
        db.Trips.AddRange(tripMine, tripOther);
        await db.SaveChangesAsync();

        db.Tickets.AddRange(
            new Ticket
            {
                TicketNumber = "T-MINE-1", TripId = tripMine.Id, PassengerName = "راكب أ", SeatNumber = 1,
                Price = 10, Status = TicketStatus.Issued, OfficeId = otherOffice.Id, IssuedAtUtc = t.Clock.UtcNow
            },
            new Ticket
            {
                TicketNumber = "T-OTHER-1", TripId = tripOther.Id, PassengerName = "راكب ب", SeatNumber = 2,
                Price = 10, Status = TicketStatus.Issued, OfficeId = otherOffice.Id, IssuedAtUtc = t.Clock.UtcNow
            });
        await db.SaveChangesAsync();

        var supervisor = new Actor(userA.Id, userA.UserName, Role.Supervisor, "test", office.Id);
        var owner = new Actor(userA.Id, "owner", Role.Owner, "test", null);
        return (t, db, supervisor, owner, "T-MINE-1", "T-OTHER-1");
    }

    [Fact(DisplayName = "قاعدة مقفولة: المشرف يجد تذكرة رحلته المسندة ولا يجد تذكرة رحلة غيره")]
    public async Task Supervisor_Finds_Own_Trip_Ticket_Only()
    {
        var (t, db, supervisor, owner, myTicket, otherTicket) = await Setup();
        await using var _ = t;
        var svc = new BarcodeService(db);

        var mine = await svc.LookupAsync(supervisor, myTicket);
        Assert.NotNull(mine);
        Assert.Equal("ticket", mine!.Kind);

        Assert.Null(await svc.LookupAsync(supervisor, otherTicket));

        Assert.NotNull(await svc.LookupAsync(owner, myTicket));
        Assert.NotNull(await svc.LookupAsync(owner, otherTicket));
    }

    [Fact(DisplayName = "قاعدة مقفولة: المشرف يفتح تذكرة رحلته من الرابط المباشر ولا يفتح تذكرة غيره")]
    public async Task Supervisor_Opens_Own_Trip_Ticket_By_Id_Only()
    {
        var (t, db, supervisor, owner, myTicket, otherTicket) = await Setup();
        await using var _ = t;
        var svc = new BarcodeService(db);

        // ١) البحث في الماسح يجد تذكرة رحلته.
        var hit = await svc.LookupAsync(supervisor, myTicket);
        Assert.NotNull(hit);
        Assert.Equal("ticket", hit!.Kind);

        // ٢) فتح صفحة التذكرة بالمعرّف يُسمح به لنفس التذكرة (كان يُرفض قبل الإصلاح).
        var mineId = await db.Tickets.AsNoTracking().Where(x => x.TicketNumber == myTicket).Select(x => x.Id).FirstAsync();
        Assert.True(await TicketAccessService.CanOpenAsync(db, supervisor, mineId));

        // ٣) تذكرة رحلة مشرف آخر: لا يجدها بالبحث ولا يفتحها بالمعرّف.
        var otherId = await db.Tickets.AsNoTracking().Where(x => x.TicketNumber == otherTicket).Select(x => x.Id).FirstAsync();
        Assert.Null(await svc.LookupAsync(supervisor, otherTicket));
        Assert.False(await TicketAccessService.CanOpenAsync(db, supervisor, otherId));

        // ٤) المالك يفتح الاثنتين.
        Assert.True(await TicketAccessService.CanOpenAsync(db, owner, mineId));
        Assert.True(await TicketAccessService.CanOpenAsync(db, owner, otherId));
    }
}
