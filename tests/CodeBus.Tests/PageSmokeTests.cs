using System.Net;
using System.Text.RegularExpressions;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

public sealed class DevApp : WebApplicationFactory<Program>
{
    public string DbPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"codebus-dev-{Guid.NewGuid():N}.db");
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Database:ConnectionString", $"Data Source={DbPath}");
        builder.UseSetting("Seed:DemoData", "false");
        builder.UseSetting("Seed:OwnerUserName", "owner");
        builder.UseSetting("Seed:OwnerPassword", "Owner@2026");
        builder.UseSetting("Seed:OwnerFullName", "مالك الاختبار");
    }
}

/// <summary>صفحات المالك الأساسية تُفتح بلا خطأ 500 (قفل بعد عيب شاشة الرحلة).</summary>
public class PageSmokeTests
{
    private static HttpClient Client(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = true, HandleCookies = true, BaseAddress = new Uri("https://localhost")
    });

    private static async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> app)
    {
        var client = Client(app);
        var html = await client.GetStringAsync("/Account/Login");
        var token = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        var res = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "owner", ["Password"] = "Owner@2026", ["ReturnUrl"] = "", ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return client;
    }

    [Fact(DisplayName = "شاشة الرحلة تُفتح بلا خطأ (وفيها نافذتا التحصيل والتحويل)")]
    public async Task Trip_Details_Renders()
    {
        using var app = new DevApp();
        int tripId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
            var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner);
            var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
            var office = new Office { Code = "PS", Name = "مكتب الفحص", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            var bus = new Bus { Number = "PS1", SeatCapacity = 30, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
            var driver = new Driver { FullName = "سائق", Phone = "01111110002", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Buses.Add(bus); db.Drivers.Add(driver);
            await db.SaveChangesAsync();
            var trips = scope.ServiceProvider.GetRequiredService<TripService>();
            var dep = clock.UtcNow.AddDays(1);
            var trip = await trips.CreateAsync(actor, new CreateTripRequest
            {
                LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
                Date = Fmt.ToCairo(dep).ToString("yyyy-MM-dd"), Time = Fmt.ToCairo(dep).ToString("HH:mm"),
                BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id, TicketPrice = 300m, OfficeId = office.Id
            });
            Assert.True(trip.Succeeded, trip.Error);
            tripId = trip.Value!.Id;
            var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
            Assert.True((await booking.BookSeatAsync(new BookSeatRequest { TripId = tripId, SeatNumber = 1, PassengerName = "راكب", PassengerPhone = "01000000123", PaidCash = 300m }, actor)).Succeeded);
        }
        var client = await LoginAsync(app);
        var res = await client.GetAsync("/Trips/Details/" + tripId);
        var body = await res.Content.ReadAsStringAsync();
        System.IO.File.WriteAllText("/tmp/details-500.html", body);
        Assert.True(res.StatusCode == HttpStatusCode.OK, "الحالة: " + (int)res.StatusCode);
        Assert.Contains("تحصيل من الموظفين", body);
        Assert.Contains("تحويل بين الموظفين", body);
        Assert.Contains("CashBoxId", body);   // الخزائن المتعددة (٢٤ ديسمبر)
    }
}
