using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل عطب ٢٧ ديسمبر: شاشة «تعديل الرحلة» كانت تعرض «— اختر الحافلة —» بلا خيارات،
/// لأن القوائم تُرشَّح على مكتب الرحلة وحده بينما الحافلات مسجّلة على مكتب آخر.
/// القفل يثبت السبب (تصفية المكتب تُفرغ القائمة) ويمنع رجوع الكود إلى التصفية الضيّقة.
/// </summary>
public class TripsEditLookupTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "تصفية القوائم على مكتب الرحلة تُفرغها عندما تكون الحافلة على مكتب آخر")]
    public async Task Office_Filter_Empties_Lookups_When_Bus_Is_Elsewhere()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 19, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var a = new Office { Code = "OFA", Name = "مكتب أ", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var b = new Office { Code = "OFB", Name = "مكتب ب", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var ownerUser = new AppUser { UserName = "ownerEL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = a.Id };
        db.Users.Add(ownerUser);
        await db.SaveChangesAsync();
        var actor = new Actor(ownerUser.Id, "ownerEL", Role.Owner, "اختبار", a.Id);
        await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "EL-900", SeatCapacity = 50, BusType = "مكيفة", OfficeId = b.Id });

        Assert.Empty(await fleet.ListBusesAsync(actor, a.Id));     // التصفية على مكتب الرحلة = قائمة فارغة
        Assert.Single(await fleet.ListBusesAsync(actor, null));    // بلا تصفية = خيارات تظهر
    }

    [Fact(DisplayName = "شاشة تعديل الرحلة لا تُرشِّح القوائم على مكتب الرحلة لمن يرى كل المكاتب")]
    public void Edit_Does_Not_Filter_Lookups_To_Trip_Office()
    {
        var ctl = Read("Controllers", "TripsController.cs");
        Assert.Contains("EditLookupOffice", ctl);
        Assert.Contains("ListBusesAsync(actor, EditLookupOffice(actor, trip.OfficeId)", ctl);
        Assert.Contains("ListDriversAsync(actor, EditLookupOffice(actor, trip.OfficeId)", ctl);
        Assert.DoesNotContain("ListBusesAsync(actor, trip.OfficeId", ctl);
        Assert.DoesNotContain("ListDriversAsync(actor, trip.OfficeId", ctl);
    }
}
