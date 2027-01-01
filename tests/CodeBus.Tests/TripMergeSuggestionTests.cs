using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// اقتراح دمج الرحلات الضعيفة (طلب main ٢٧ ديسمبر): رحلتان على نفس الخط في نفس اليوم،
/// كلتاهما أقل من حدّ الإشغال، وبينهما أقل من ٣ ساعات، ومجموعهما يتسع في حافلة واحدة.
/// اقتراح فقط: لا دمج ولا إلغاء ولا حجز.
/// </summary>
public class TripMergeSuggestionTests
{
    private static async Task<(TestDb fx, CodeBusDbContext db, Office office, TripMergeSuggestionService svc)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "MG", Name = "مكتب الدمج", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var svc = new TripMergeSuggestionService(db, new SettingsService(db), fx.Clock);
        return (fx, db, office, svc);
    }

    private static async Task<Trip> AddTripAsync(CodeBusDbContext db, TestDb fx, Office office, string line,
        DateTime departureUtc, int capacity, int sold, int day)
    {
        var trip = new Trip
        {
            Code = "M" + day, LineName = line, OriginCity = "القاهرة", DestinationCity = "أسيوط",
            DepartureAtUtc = departureUtc, ArrivalAtUtc = departureUtc.AddHours(4),
            SeatCapacity = capacity, TicketPrice = 100, Status = TripStatus.Scheduled,
            OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        for (var i = 1; i <= sold; i++)
        {
            db.Tickets.Add(new Ticket
            {
                TicketNumber = $"{trip.Code}-{i}", TripId = trip.Id, SeatNumber = i, PassengerName = "راكب " + i,
                Price = 100, PaidAmount = 100, Status = TicketStatus.Issued,
                IssuedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id
            });
        }
        await db.SaveChangesAsync();
        return trip;
    }

    [Fact(DisplayName = "دمج: رحلتان ضعيفتان بنفس الخط واليوم وبينهما ساعتان ⇒ اقتراح واحد")]
    public async Task Suggests_pair_of_weak_trips()
    {
        var (fx, db, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var day = new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc);   // ٦ ص القاهرة
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day, 49, 5, 1);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day.AddHours(2), 49, 7, 2);

        var list = await svc.FindAsync(null);
        Assert.Single(list);
        Assert.Equal(5, list[0].ASold);
        Assert.Equal(7, list[0].BSold);
        Assert.Equal(12, list[0].Combined);
        Assert.Equal(49, list[0].Capacity);
        Assert.Equal("2026-12-28", list[0].Day);
    }

    [Fact(DisplayName = "دمج: فارق ٥ ساعات ⇒ لا اقتراح")]
    public async Task No_suggestion_when_gap_large()
    {
        var (fx, db, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var day = new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day, 49, 3, 1);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day.AddHours(5), 49, 3, 2);

        Assert.Empty(await svc.FindAsync(null));
    }

    [Fact(DisplayName = "دمج: مجموعهما أكبر من الحافلة ⇒ لا اقتراح")]
    public async Task No_suggestion_when_does_not_fit()
    {
        var (fx, db, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var day = new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day, 10, 9, 1);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day.AddHours(1), 10, 9, 2);

        Assert.Empty(await svc.FindAsync(null));
    }

    [Fact(DisplayName = "دمج: رحلة واحدة قوية ⇒ لا اقتراح، والملغاة لا تُحسب ركابًا")]
    public async Task No_suggestion_for_strong_or_cancelled()
    {
        var (fx, db, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var day = new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day, 49, 3, 1);
        var strong = await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day.AddHours(1), 49, 40, 2);

        Assert.Empty(await svc.FindAsync(null));

        // الملغاة لا تُحسب: ٣ + ٤٠ ملغاة = ٣ فقط ⇒ ما زال لا اقتراح؛ وبعد إلغاء القوية يبقى ضعيفًا وحده.
        var ticket = await db.Tickets.FirstAsync(t => t.TripId == strong.Id);
        ticket.Status = TicketStatus.Cancelled;
        await db.SaveChangesAsync();
        Assert.Empty(await svc.FindAsync(null));
    }

    [Fact(DisplayName = "دمج: خطان مختلفان في نفس اليوم ⇒ لا اقتراح")]
    public async Task No_suggestion_across_lines()
    {
        var (fx, db, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var day = new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day, 49, 3, 1);
        await AddTripAsync(db, fx, office, "القاهرة - المنصورة", day.AddHours(1), 49, 3, 2);

        Assert.Empty(await svc.FindAsync(null));
    }

    [Fact(DisplayName = "دمج: لا يُقترح دمج رحلتين من مكتبين مختلفين، ويُقترح داخل المكتب")]
    public async Task Office_scope_filters()
    {
        var (fx, db, office, svc) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var other = new Office { Code = "M2", Name = "مكتب آخر", Group = "cairo", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(other);
        await db.SaveChangesAsync();

        var day = new DateTime(2026, 12, 28, 4, 0, 0, DateTimeKind.Utc);
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day, 49, 3, 1);
        await AddTripAsync(db, fx, other, "القاهرة - أسيوط", day.AddHours(1), 49, 3, 2);

        // الدمج لا يعبر بين مكتبين: الرحلة الثانية تتبع مكتبًا آخر وركابها ليسوا في نفس التشغيل.
        Assert.Empty(await svc.FindAsync(null));
        Assert.Empty(await svc.FindAsync(other.Id));

        // رحلة ثانية داخل نفس المكتب ⇒ اقتراح، ويظهر في نطاق مكتبه.
        await AddTripAsync(db, fx, office, "القاهرة - أسيوط", day.AddHours(2), 49, 4, 3);
        Assert.Single(await svc.FindAsync(office.Id));
    }
}
