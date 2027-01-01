using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة ب (أمر المالك ٢٨ ديسمبر): «لا رحلة بلا فحص» — لا انتقال إلى «انطلقت» بلا فحص ما قبل الرحلة
/// موقّع، والمحاولة تُسجَّل في التدقيق باسم من حاول (المخالفة باسم المسؤول). وبعد الفحص يمرّ الانطلاق.
/// </summary>
public class PreTripDepartureGuardTests
{
    [Fact(DisplayName = "لا انطلاق بلا فحص موقّع · المحاولة تُسجَّل · وبعد الفحص يمرّ")]
    public async Task Departure_Requires_Signed_Check()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "PT1", Name = "مكتب الفحص", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerPT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerPT", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(actor, new CreateBusRequest { Number = "PT-1", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = new Driver { FullName = "سائق الفحص", OfficeId = office.Id, IsActive = true };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var trips = new TripService(db, fx.Clock, audit);
        var trip = (await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "القاهرة — المنيا", OriginCity = "القاهرة", DestinationCity = "المنيا",
            TicketPrice = 180m, DurationMinutes = 240, Date = "2026-12-29", Time = "07:00",
            OfficeId = office.Id, BusId = bus.Id, DriverId = driver.Id
        })).Value!;

        // ١) بلا فحص ⇒ رفض واضح
        var denied = await trips.ChangeStatusAsync(actor, trip.Id, TripStatus.Departed);
        Assert.False(denied.Succeeded);
        Assert.Equal("pretrip_required", denied.Code);

        // ٢) المحاولة مسجّلة في التدقيق باسم من حاول
        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "منع انطلاق بلا فحص").ToListAsync();
        var entry = Assert.Single(log);
        Assert.Contains("ownerPT", entry.Details);

        // ٣) بعد فحص كامل موقّع ⇒ يمرّ
        var checks = new PreTripCheckService(db, fx.Clock, audit);
        var items = PreTripCheckService.All.Select(c => new PreTripCheckService.ItemInput(c.Key, "ok", null)).ToList();
        // أمر المالك ٢٨ ديسمبر: لا اكتمال بلا صورة لكل بند مصوَّر ولا بلا توقيع.
        var photos = CodeBus.Core.Services.PreTripCheckService.PhotoCatalog
            .ToDictionary(c => c.Key, c => "pretrip/photo.jpg");
        var saved = await checks.SaveAsync(actor, trip.Id, bus.Id, "سائق الفحص", "pretrip/x.jpg", items, photos, "pretrip/sign.png");
        Assert.True(saved.Ok, saved.Message);
        var ok = await trips.ChangeStatusAsync(actor, trip.Id, TripStatus.Departed);
        Assert.True(ok.Succeeded, ok.Error);
    }
}
