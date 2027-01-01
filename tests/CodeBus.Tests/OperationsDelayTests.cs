using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل بند «تأخير ٣٠د» في التشغيل اليومي (٢٧ ديسمبر): الزر كان يرسل نموذجًا عاديًا إلى إجراء
/// يعيد JSON، فيرى الموظف نصًا خامًا بلا رسالة عربية. القفل يمنع رجوعه.
/// </summary>
public class OperationsDelayTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "زر التأخير يُرسَل بالخلفية ويقرأ الرد العربي — لا نموذج خام إلى JSON")]
    public void Operations_Delay_Button_Posts_With_Fetch()
    {
        var view = Read("Views", "Operations", "Index.cshtml");
        Assert.Contains("js-delay-form", view);
        Assert.Contains("fetch('/Trips/Delay'", view);
        Assert.Contains("j.error", view);          // نص الخطأ العربي من الخادم يُعرض كما هو
        // الزر نفسه بلا onclick (الرسالة والتأكيد صارا داخل المعالج)
        var i = view.IndexOf("تأخير ٣٠د", StringComparison.Ordinal);
        Assert.True(i > 0);
        var open = view.LastIndexOf("<button", i, StringComparison.Ordinal);
        var tag = view[open..i];
        Assert.DoesNotContain("onclick", tag);
    }

    private static async Task<(TestDb fx, CodeBusDbContext db, TripService svc, Actor owner, Trip past, Trip future)> SetupAsync()
    {
        var fx = new TestDb();
        var db = await fx.CreateAsync();
        var office = new Office { Code = "ODL", Name = "مكتب التأخير", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var u = new AppUser { UserName = "ownDL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        var now = fx.Clock.UtcNow;
        var past = new Trip { Code = "T-PAST", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", BusNumber = "1", OfficeId = office.Id, DepartureAtUtc = now.AddHours(-1), ArrivalAtUtc = now.AddHours(2), CreatedAtUtc = now };
        var future = new Trip { Code = "T-FUT", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", BusNumber = "2", OfficeId = office.Id, DepartureAtUtc = now.AddHours(3), ArrivalAtUtc = now.AddHours(6), CreatedAtUtc = now };
        db.Trips.AddRange(past, future);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new TripService(db, fx.Clock, audit),
            new Actor(u.Id, "ownDL", Role.Owner, "اختبار", null), past, future);
    }

    [Fact(DisplayName = "التأخير: رحلة قادمة تُزحزح ٣٠ دقيقة، ورحلة انتهى موعدها تُرفض برسالة عربية")]
    public async Task Delay_Shifts_Future_And_Refuses_Past()
    {
        var (fx, db, svc, owner, past, future) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var before = future.DepartureAtUtc;
        var ok = await svc.DelayAsync(owner, future.Id, 30);
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(before.AddMinutes(30), ok.Value.NextUtc);
        Assert.Equal(before, ok.Value.PreviousUtc);
        Assert.Equal(before.AddMinutes(30), (await db.Trips.FindAsync(future.Id))!.DepartureAtUtc);

        var bad = await svc.DelayAsync(owner, past.Id, 30);
        Assert.False(bad.Succeeded);
        Assert.Contains("انتهت الرحلة", bad.Error);

        var wrong = await svc.DelayAsync(owner, future.Id, 5000);
        Assert.False(wrong.Succeeded);
        Assert.Contains("١", wrong.Error);
    }
}
