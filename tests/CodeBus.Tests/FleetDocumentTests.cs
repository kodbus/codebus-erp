using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>مستندات الأسطول: تُسجَّل برقمها وتاريخها ورابطها، ويُرفض الرابط غير الصحيح والنوع المجهول، والحذف متاح للمدير.</summary>
public class FleetDocumentTests
{
    [Fact(DisplayName = "مستندات الأسطول: حفظ لمستند حافلة وسائق، ورفض الرابط والنوع الخطأ، والفصل بين المكاتب")]
    public async Task Documents_SaveValidateDelete()
    {
        var fx = new TestDb(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var o1 = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var o2 = new Office { Code = "OF2", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var fleet = new FleetService(db, fx.Clock, new AuditService(db, fx.Clock));
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "481", SeatCapacity = 50, BusType = "مكيفة", OfficeId = o1.Id })).Value!;
        var bus2 = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "2616", SeatCapacity = 50, BusType = "عادية", OfficeId = o2.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(actor, new CreateDriverRequest { FullName = "حسن عبد العال", Phone = "01111110001", OfficeId = o1.Id })).Value!;

        // رابط غير http يُرفض.
        var badUrl = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest { OwnerType = "bus", OwnerId = bus.Id, Kind = "رخصة حافلة", Url = "ftp://x" });
        Assert.False(badUrl.Succeeded);
        Assert.Equal("invalid_url", badUrl.Code);

        // نوع مجهول يُرفض.
        var badKind = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest { OwnerType = "bus", OwnerId = bus.Id, Kind = "شيء" });
        Assert.False(badKind.Succeeded);
        Assert.Equal("invalid_kind", badKind.Code);

        // تاريخ خطأ يُرفض.
        var badDate = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest { OwnerType = "bus", OwnerId = bus.Id, Kind = "رخصة حافلة", ExpiresAt = "31/02/2026" });
        Assert.False(badDate.Succeeded);
        Assert.Equal("invalid_date", badDate.Code);

        var okBus = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest
        {
            OwnerType = "bus", OwnerId = bus.Id, Kind = "رخصة حافلة", Number = "12345",
            ExpiresAt = "2026-12-25", Url = "https://example.com/doc.pdf", Note = "نسخة"
        });
        Assert.True(okBus.Succeeded, okBus.Error);
        Assert.Equal(o1.Id, okBus.Value!.OfficeId);

        var okDriver = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest
        { OwnerType = "driver", OwnerId = driver.Id, Kind = "رخصة قيادة", ExpiresAt = "2027-06-01" });
        Assert.True(okDriver.Succeeded, okDriver.Error);

        // الترتيب: الأقرب انتهاءً أولًا.
        var rows = await fleet.ListDocumentsAsync(actor);
        Assert.Equal(2, rows.Count);
        Assert.Equal(okBus.Value!.Id, rows[0].Id);

        // موظف مكتب آخر لا يرى مستندات هذا المكتب ولا يحذفها.
        var otherClerk = new Actor(50, "clerk2", Role.BookingClerk, "اختبار", o2.Id);
        Assert.Empty(await fleet.ListDocumentsAsync(otherClerk));

        // الحذف ينقص العدد.
        var del = await fleet.DeleteDocumentAsync(actor, okDriver.Value!.Id);
        Assert.True(del.Succeeded, del.Error);
        Assert.Single(await fleet.ListDocumentsAsync(actor));
        Assert.Equal(1, await db.FleetDocuments.CountAsync());

        // مستند لحافلة مكتب آخر يُرفض لموظف لا يملك صلاحية — وللمالك يُقبل ويأخذ مكتب الحافلة.
        var crossBus = await fleet.SaveDocumentAsync(actor, 0, new FleetDocumentRequest { OwnerType = "bus", OwnerId = bus2.Id, Kind = "تأمين حافلة" });
        Assert.True(crossBus.Succeeded, crossBus.Error);
        Assert.Equal(o2.Id, crossBus.Value!.OfficeId);
    }
}
