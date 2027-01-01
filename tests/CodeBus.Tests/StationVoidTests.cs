using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٧ ديسمبر: **إبطال بدل حذف** للمحطة — «حذف محطة من الخط» لا يمحو الصف،
/// بل يخرجها من القوائم ويُبقي سجلها، فتبقى التذاكر والرحلات القديمة مفهومة.
/// </summary>
public class StationVoidTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, Actor owner, CustomerService svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 3, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "SV", Name = "مكتب المحطات", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerSV", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerSV", Role.Owner, "اختبار", office.Id);
        var svc = new CustomerService(db, fx.Clock, new AuditService(db, fx.Clock));
        return (fx, db, actor, svc);
    }

    [Fact(DisplayName = "إبطال المحطة: الصف يبقى، تخرج من القوائم، وسطر السجل يذكر السبب")]
    public async Task Station_void_keeps_row()
    {
        var (fx, db, owner, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var st = await svc.AddStationAsync(owner, "موقف تجريبي", "سوهاج");
        Assert.True(st.Succeeded, st.Error);
        var id = st.Value!.Id;

        var r = await svc.DeleteStationAsync(owner, id);
        Assert.True(r.Succeeded, r.Error);

        // الصف ما زال موجودًا في القاعدة (لا حذف أثر).
        var row = await db.Stations.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
        Assert.NotNull(row);
        Assert.False(row!.IsActive);

        // لكنه خرج من قائمة المحطات النشطة.
        var active = await svc.StationsAsync(default);
        Assert.DoesNotContain(active, s => s.Id == id);

        var log = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Station" && a.EntityId == id.ToString())
            .OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("إبطال محطة", log.Action);
        Assert.Contains("موقف تجريبي", log.Details);
    }

    [Fact(DisplayName = "إبطال المحطة: تُبطل ولو كانت مستخدمة في خط، ويُذكر استخدامها في السجل")]
    public async Task Station_void_works_even_when_used()
    {
        var (fx, db, owner, svc) = await SetupAsync();
        await using var _fx = fx;
        await using var _db = db;

        var from = await svc.AddStationAsync(owner, "موقف أ", "سوهاج");
        var to = await svc.AddStationAsync(owner, "موقف ب", "سوهاج");
        Assert.True(from.Succeeded && to.Succeeded);

        var routes = new RouteService(db, new AuditService(db, fx.Clock));
        var added = await routes.AddAsync(owner, from.Value!.Id, to.Value!.Id, 75m, 30, 1m, null);
        Assert.True(added.Succeeded, added.Error);

        var r = await svc.DeleteStationAsync(owner, from.Value.Id);
        Assert.True(r.Succeeded, r.Error);

        var row = await db.Stations.AsNoTracking().FirstAsync(s => s.Id == from.Value.Id);
        Assert.False(row.IsActive);   // أُبطلت ولم تُحذف، والخط كما هو

        var log = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Station" && a.EntityId == from.Value.Id.ToString())
            .OrderByDescending(a => a.Id).FirstAsync();
        Assert.Contains("خطوط", log.Details);
    }
}
