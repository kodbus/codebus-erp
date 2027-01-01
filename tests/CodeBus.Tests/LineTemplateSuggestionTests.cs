using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البندين ٢٣ و٢٨ (رجوع ٢٨ ديسمبر):
/// ٢٣ — خانة «قالب الخط» لا تبقى فارغة: إن لم يُحفظ قالب، تُقترح القوالب من الرحلات السابقة (اسم/مدينتان/وقت/سعر).
/// ٢٨ — السعر المقترح رقم محسوب يظهر بجانب السعر وفي تقرير الخطوط، ولا يُكتب تلقائيًا في أي رحلة.
/// </summary>
public class LineTemplateSuggestionTests
{
    [Fact(DisplayName = "البند ٢٣: بلا قوالب محفوظة تُقترح من الرحلات السابقة")]
    public async Task Suggestions_Come_From_Past_Trips_When_No_Template_Saved()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "LT", Name = "مكتب القوالب", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        for (var i = 0; i < 3; i++)
            db.Trips.Add(new Trip
            {
                Code = "LT-" + i, LineName = "سوهاج - القاهرة", OriginCity = "سوهاج", DestinationCity = "القاهرة",
                DepartureAtUtc = fx.Clock.UtcNow.AddDays(-i - 1).Date.AddHours(8), ArrivalAtUtc = fx.Clock.UtcNow.AddDays(-i - 1).Date.AddHours(12),
                SeatCapacity = 49, TicketPrice = 120, Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = fx.Clock.UtcNow
            });
        await db.SaveChangesAsync();

        var svc = new LineTemplateService(db, fx.Clock, new AuditService(db, fx.Clock));
        Assert.Empty(await svc.ListAsync(new Actor(1, "owner", Role.Owner, "اختبار")));

        var suggested = await svc.SuggestionsFromTripsAsync(office.Id);
        var one = Assert.Single(suggested);
        Assert.Equal("سوهاج - القاهرة", one.Name);
        Assert.Equal("سوهاج", one.OriginCity);
        Assert.Equal("القاهرة", one.DestinationCity);
        Assert.Equal("10:00", one.DepartureTime);      // ٨ ص UTC = ١٠ ص القاهرة
        Assert.Equal(120m, one.TicketPrice);
        Assert.True(one.Id < 0);                        // اقتراح لا قالب محفوظ
    }

    [Fact(DisplayName = "البند ٢٨: السعر المقترح = متوسط ما دُفع فعلًا، ولا يُفرض على الرحلة")]
    public void Suggested_Price_Is_Average_Collected_Not_A_Write()
    {
        var row = new LineProfitService.Row("سوهاج - القاهرة", Trips: 2, Tickets: 4, Revenue: 480m, Expenses: 200m, Profit: 280m, Seats: 98);
        Assert.Equal(120m, row.SuggestedPrice);
        Assert.Equal(0m, new LineProfitService.Row("خط بلا بيع", 1, 0, 0m, 0m, 0m).SuggestedPrice);
    }
}
