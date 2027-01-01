using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل تنبيه «الرحلة الضعيفة» (أمر المالك ٢٨ ديسمبر):
/// يُقيَّد مرة واحدة في اليوم لكل رحلة (لا تكرار عند كل فتح للوحة)،
/// وعنوانه يسمّي الواقعة (الخط وموعد الانطلاق) ويحمل مرجع الرحلة ليُفتح بضغطة.
/// </summary>
public class WeakTripAlertTests
{
    [Fact(DisplayName = "تنبيه واحد في اليوم لكل رحلة، وعنوانه يسمّي الخط والانطلاق، ومرجعه الرحلة")]
    public async Task Raises_Once_Per_Day_With_Named_Subject()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 18, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "WT1", Name = "مكتب التنبيه", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        // رحلة بعد ساعتين بإشغال منخفض (٥ من ٥٠ = ١٠٪) داخل نافذة ٦ ساعات
        db.Trips.Add(new Trip
        {
            OfficeId = office.Id, LineName = "القاهرة - أسوان", OriginCity = "القاهرة", DestinationCity = "أسوان",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(2), SeatCapacity = 50, TicketPrice = 300m,
            Status = TripStatus.Scheduled, CreatedAtUtc = fx.Clock.UtcNow
        });
        await db.SaveChangesAsync();
        var trip = await db.Trips.FirstAsync();

        var svc = new WeakTripAlertService(db, new SettingsService(db), fx.Clock, new NotificationService(db, fx.Clock));

        Assert.Equal(1, await svc.RaiseForWeakTripsAsync(null));
        // الفتح الثاني في نفس اليوم لا يُكرّر
        Assert.Equal(0, await svc.RaiseForWeakTripsAsync(null));

        var rows = await db.OwnerNotifications.Where(n => n.Kind == "weak_trip").ToListAsync();
        var n = Assert.Single(rows);
        Assert.Contains("القاهرة - أسوان", n.Title);
        Assert.Contains("انطلاق", n.Title);
        Assert.Equal("trip", n.RefType);
        Assert.Equal(trip.Id, n.RefId);
        Assert.Contains("المطلوب", n.Detail);
    }
}
