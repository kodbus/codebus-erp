using System.Net;
using System.Net.Http.Json;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ٢٠ (رجوع ٢٨ ديسمبر): لوحة «آخر حجوزات هذا الرقم» لا تختفي من نافذة البيع بلا أثر.
/// اللوحة موجودة في الصفحة، ونقطة آخر الحجوزات تعمل، والرد الفارغ يعني «لا حجوزات سابقة» لا اختفاء.
/// </summary>
public class RecentBookingsPanelTests
{
    private const string OwnerPassword = "Owner@2026";

    private static HttpClient Client(WebApp app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = true,
        HandleCookies = true,
        BaseAddress = new Uri("https://localhost")
    });

    private static async Task<HttpClient> LoginAsync(WebApp app)
    {
        var client = Client(app);
        var html = await client.GetStringAsync("/Account/Login");
        var m = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "owner",
            ["Password"] = OwnerPassword,
            ["ReturnUrl"] = "",
            ["__RequestVerificationToken"] = m.Groups[1].Value
        }));
        return client;
    }

    [Fact(DisplayName = "البند ٢٠: حاوية اللوحة موجودة في صفحة الرحلة بجوار خانة الهاتف")]
    public async Task Panel_Exists_Next_To_Phone_Field()
    {
        await using var app = new WebApp();
        using var client = await LoginAsync(app);

        int tripId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
            var office = new Office { Code = "RB", Name = "مكتب اللوحة", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            var bus = new Bus { Number = "RB-1", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Buses.Add(bus);
            await db.SaveChangesAsync();
            var trip = new Trip
            {
                Code = "RB-001", LineName = "جهينة ← المرج", OriginCity = "جهينة", DestinationCity = "المرج",
                DepartureAtUtc = clock.UtcNow.AddHours(3), ArrivalAtUtc = clock.UtcNow.AddHours(5),
                SeatCapacity = 49, TicketPrice = 50, Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = clock.UtcNow
            };
            db.Trips.Add(trip);
            await db.SaveChangesAsync();
            tripId = trip.Id;
        }

        var page = await client.GetStringAsync($"/Trips/Details/{tripId}");
        Assert.Contains("id=\"tmPhone\"", page);
        Assert.Contains("id=\"tmRecent\"", page);
        Assert.Contains("/Tickets/RecentByPhone", page);
        // اللوحة لا تختفي بلا كلمة: الرد الفارغ صار رسالة صريحة
        Assert.Contains("لا حجوزات سابقة لهذا الرقم", page);
        Assert.Contains("تعذّر جلب آخر الحجوزات", page);
    }

    [Fact(DisplayName = "البند ٢٠: نقطة آخر الحجوزات ترجع آخر حجزين لنفس الرقم")]
    public async Task Endpoint_Returns_Last_Bookings_For_Phone()
    {
        await using var app = new WebApp();
        using var client = await LoginAsync(app);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
            var office = new Office { Code = "RB2", Name = "مكتب ٢", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            var bus = new Bus { Number = "RB-2", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Buses.Add(bus);
            await db.SaveChangesAsync();
            var trip = new Trip
            {
                Code = "RB-002", LineName = "طهطا ← سوهاج", OriginCity = "طهطا", DestinationCity = "سوهاج",
                DepartureAtUtc = clock.UtcNow.AddHours(2), ArrivalAtUtc = clock.UtcNow.AddHours(4),
                SeatCapacity = 49, TicketPrice = 40, Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = clock.UtcNow
            };
            db.Trips.Add(trip);
            await db.SaveChangesAsync();
            var owner = db.Users.First(u => u.Role == Role.Owner);
            for (var i = 0; i < 3; i++)
                db.Tickets.Add(new Ticket
                {
                    TicketNumber = $"RB{i}", TripId = trip.Id, SeatNumber = i + 1, PassengerName = "راكب " + (i + 1),
                    PassengerPhone = "01095058566", Price = 40m, PaidAmount = 40m, PaidCash = 40m,
                    Status = TicketStatus.Issued, IssuedAtUtc = clock.UtcNow, OfficeId = office.Id, IssuedByUserId = owner.Id
                });
            await db.SaveChangesAsync();
        }

        var rows = await client.GetFromJsonAsync<List<Dictionary<string, object>>>("/Tickets/RecentByPhone?phone=01095058566");
        Assert.NotNull(rows);
        Assert.Equal(2, rows!.Count);      // آخر حجزين لا أكثر
        Assert.All(rows, r => Assert.Equal("01095058566", r["phone"]?.ToString()));
    }
}
