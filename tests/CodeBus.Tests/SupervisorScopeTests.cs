using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قاعدة المالك: المشرف يرى رحلته المسندة فقط بعد ربط حسابه بسجل مشرف؛
/// وقبل الربط يبقى على سلوكه القديم (مجموعة مكتبه) حتى لا يتعطّل في العمل.
/// </summary>
public class SupervisorScopeTests
{
    private static async Task<(TestDb T, CodeBusDbContext Db, int SupA, int SupB, int TripA, int TripB, int UserId, int OfficeId)> Setup()
    {
        var t = new TestDb();
        var db = await t.CreateAsync();
        var office = new Office { Name = "مكتب اختبار", Code = "T1", IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var supA = new Supervisor { FullName = "مشرف أ", Phone = "01000000011", OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        var supB = new Supervisor { FullName = "مشرف ب", Phone = "01000000012", OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Supervisors.AddRange(supA, supB);
        var user = new AppUser { UserName = "sup-a", FullName = "مشرف أ", Role = Role.Supervisor, OfficeId = office.Id, IsActive = true, CreatedAtUtc = t.Clock.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        Trip NewTrip(int supId) => new()
        {
            Code = "R-T" + supId, LineName = "خط", OriginCity = "القاهرة", DestinationCity = "أسيوط",
            DepartureAtUtc = t.Clock.UtcNow.AddDays(1), SeatCapacity = 10, TicketPrice = 10,
            Status = TripStatus.Scheduled, OfficeId = office.Id, SupervisorId = supId, CreatedAtUtc = t.Clock.UtcNow
        };
        var tripA = NewTrip(supA.Id); var tripB = NewTrip(supB.Id);
        db.Trips.AddRange(tripA, tripB);
        await db.SaveChangesAsync();
        return (t, db, supA.Id, supB.Id, tripA.Id, tripB.Id, user.Id, office.Id);
    }

    [Fact(DisplayName = "قاعدة مقفولة: المشرف المربوط يفتح رحلته فقط، ورحلة غيره تُرفض")]
    public async Task Linked_Supervisor_Sees_Own_Trip_Only()
    {
        var (t, db, supA, supB, tripA, tripB, userId, officeId) = await Setup();
        await using var _ = t;
        // ربط الحساب بسجل المشرف أ
        var sup = await db.Supervisors.FirstAsync(x => x.Id == supA);
        sup.UserId = userId;
        await db.SaveChangesAsync();

        var svc = new TripService(db, t.Clock, new AuditService(db, t.Clock));
        var actor = new Actor(userId, "sup-a", Role.Supervisor, "اختبار", officeId);
        Assert.NotNull(await svc.GetDetailsAsync(tripA, actor));
        Assert.Null(await svc.GetDetailsAsync(tripB, actor));
    }

    [Fact(DisplayName = "قاعدة مقفولة: المشرف غير المربوط يبقى على سلوكه القديم (لا يُعطَّل)")]
    public async Task Unlinked_Supervisor_Keeps_Old_Behavior()
    {
        var (t, db, supA, supB, tripA, tripB, userId, officeId) = await Setup();
        await using var _ = t;
        var svc = new TripService(db, t.Clock, new AuditService(db, t.Clock));
        var actor = new Actor(userId, "sup-a", Role.Supervisor, "اختبار", officeId);
        Assert.NotNull(await svc.GetDetailsAsync(tripA, actor));
        Assert.NotNull(await svc.GetDetailsAsync(tripB, actor));
    }
}
