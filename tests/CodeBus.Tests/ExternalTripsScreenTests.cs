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
/// أمر المالك ٢٧ ديسمبر (رسالتا 272993325 و272997829): الرحلات الخارجية **شاشة مستقلة تمامًا** —
/// قائمة وبيانات خاصة، ولا تظهر داخل شاشة الرحلات العادية. الرحلات العادية كما هي بلا تغيير.
/// </summary>
public class ExternalTripsScreenTests
{
    private const string OwnerPassword = "Owner@2026";

    private static HttpClient Client(WebApp app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = true,
        HandleCookies = true,
        BaseAddress = new Uri("https://localhost")
    });

    private static async Task<string> TokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var m = System.Text.RegularExpressions.Regex.Match(html,
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    private static async Task<HttpClient> LoginAsync(WebApp app)
    {
        var client = Client(app);
        var token = await TokenAsync(client, "/Account/Login");
        var resp = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "owner",
            ["Password"] = OwnerPassword,
            ["ReturnUrl"] = "",
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return client;
    }

    private static async Task SeedAsync(WebApp app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
        var office = new Office { Code = "EXT", Name = "مكتب خارجي", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var bus = new Bus { Number = "EXT-BUS", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        var driver = new Driver { FullName = "سائق خارجي", Phone = "01000000001", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.Add(bus); db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        var day = new DateTime(2026, 12, 29, 6, 0, 0, DateTimeKind.Utc);
        db.Trips.Add(new Trip
        {
            Code = "INT-001", LineName = "القاهرة - أسيوط", OriginCity = "القاهرة", DestinationCity = "أسيوط",
            DepartureAtUtc = day, ArrivalAtUtc = day.AddHours(4), SeatCapacity = 49, TicketPrice = 120,
            Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = clock.UtcNow
        });
        db.Trips.Add(new Trip
        {
            Code = "EXT-001", LineName = "القاهرة - مرسى مطروح", OriginCity = "القاهرة", DestinationCity = "مرسى مطروح",
            DepartureAtUtc = day.AddDays(1), ArrivalAtUtc = day.AddDays(1).AddHours(8), SeatCapacity = 49, TicketPrice = 0,
            Status = TripStatus.Scheduled, OfficeId = office.Id, CreatedAtUtc = clock.UtcNow,
            IsExternal = true, ExtDistanceKm = 500, ExtSalePrice = 9000
        });
        await db.SaveChangesAsync();
    }

    [Fact(DisplayName = "الرحلات الخارجية: شاشة مستقلة تعرض الخارجية وحدها")]
    public async Task External_screen_lists_only_external_trips()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app);

        var resp = await client.GetAsync("/ExternalTrips");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var html = Clean(await resp.Content.ReadAsStringAsync());
        Assert.Contains("EXT-001", html);
        Assert.DoesNotContain("INT-001", html);
    }

    [Fact(DisplayName = "الرحلات العادية: لا تظهر فيها الرحلات الخارجية بعد فصلها")]
    public async Task Normal_trips_screen_excludes_external()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app);

        // جدول الرحلات يعرض اسم الخط لا الكود، فالمقارنة على اسم الخط.
        var html = Clean(await client.GetStringAsync("/Trips"));
        Assert.Contains("القاهرة - أسيوط", html);
        Assert.DoesNotContain("مرسى مطروح", html);

        // «كل الرحلات» أيضًا بلا خارجية.
        var all = Clean(await client.GetStringAsync("/Trips?group="));
        Assert.DoesNotContain("مرسى مطروح", all);
    }

    [Fact(DisplayName = "الرحلات الخارجية: رابط مستقل في الشريط الجانبي، وزرها في شاشة الرحلات يقود إلى الشاشة المستقلة")]
    public async Task Nav_and_button_point_to_standalone_screen()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app);

        var html = await client.GetStringAsync("/ExternalTrips");
        Assert.Contains("asp-controller=\"ExternalTrips\"", System.IO.File.ReadAllText(Repo(Path.Combine("src", "CodeBus.Web", "Views", "Shared", "_Layout.cshtml"))));

        var trips = await client.GetStringAsync("/Trips");
        Assert.Contains("/ExternalTrips", trips);
        Assert.DoesNotContain("/Trips?external=true", trips);
    }


    [Fact(DisplayName = "عطل المالك ٢٧ ديسمبر: أي ضغط على «الرحلات الخارجية» يفتح الشاشة المستقلة لا الرحلات العادية")]
    public async Task Any_external_link_opens_the_standalone_screen()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app);

        // الرابط القديم يتحوّل إلى الشاشة المستقلة.
        var legacy = Clean(await client.GetStringAsync("/Trips?external=true"));
        Assert.Contains("شاشة مستقلة للرحلات الخارجية", legacy);
        Assert.DoesNotContain("عدد النتائج:", legacy);

        // رابط لوحة التحكم يقود إلى الشاشة المستقلة مباشرة.
        var home = await client.GetStringAsync("/");
        Assert.Contains("href=\"/ExternalTrips\"", home);
        Assert.DoesNotContain("/Trips?external=true", home);

        // مدخل القائمة أيضًا.
        Assert.Contains("href=\"/ExternalTrips\"", home);
    }


    [Fact(DisplayName = "إنشاء رحلة خارجية: نموذج مستقل يخلو من خانات الرحلة العادية (مقاعد/سعر مقعد/محطات/تكرار)")]
    public async Task External_create_form_has_only_external_fields()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app);

        var html = await client.GetStringAsync("/ExternalTrips/Create");
        // خانات الرحلة الخارجية موجودة
        foreach (var f in new[] { "ClientName", "ClientPhone", "ContractNo", "DistanceKm", "ConsumptionL100",
                                  "AgentCommission", "Deposit", "StayNights", "DriverLodging", "Parking", "Gates",
                                  "Permits", "WaitHours", "WaitRate", "SalePrice", "MarginPercent", "OtherCost" })
            Assert.Contains("name=\"" + f + "\"", html);

        // ولا خانات الرحلة العادية
        foreach (var f in new[] { "SeatCapacity", "TicketPrice", "IntermediateName", "RepeatCount", "AllocFrom", "LineName" })
            Assert.DoesNotContain("name=\"" + f + "\"", html);
    }

    [Fact(DisplayName = "إنشاء رحلة خارجية: الحفظ يُنشئها بلا مقاعد وبسعر رحلة كاملة ويظهر بيانات الجهة في شاشتها")]
    public async Task External_create_saves_full_trip()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app);

        var form = await client.GetStringAsync("/ExternalTrips/Create");
        var token = System.Text.RegularExpressions.Regex.Match(form,
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var resp = await client.PostAsync("/ExternalTrips/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["ClientName"] = "نادي الصعيد",
            ["ClientPhone"] = "01000000000",
            ["ContractNo"] = "C-77",
            ["OriginCity"] = "القاهرة",
            ["DestinationCity"] = "مرسى مطروح",
            ["Date"] = "2026-12-30",
            ["Time"] = "06:00",
            ["DurationMinutes"] = "480",
            ["DistanceKm"] = "500",
            ["ConsumptionL100"] = "28",
            ["DieselPrice"] = "22.5",
            ["DriverPay"] = "1500",
            ["SupervisorPay"] = "300",
            ["Tip"] = "200",
            ["Cards"] = "100",
            ["AgentCommission"] = "500",
            ["OtherCost"] = "150",
            ["Deposit"] = "3000",
            ["StayNights"] = "2",
            ["DriverLodging"] = "400",
            ["SupervisorLodging"] = "300",
            ["Parking"] = "50",
            ["Gates"] = "60",
            ["Permits"] = "70",
            ["WaitHours"] = "2",
            ["WaitRate"] = "100",
            ["MarginPercent"] = "20",
            ["RoundTrip"] = "true",
            ["BusId"] = (await BusAndDriverAsync(app)).Bus.ToString(),
            ["DriverId"] = (await BusAndDriverAsync(app)).Driver.ToString()
        }));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var trip = await db.Trips.AsNoTracking().FirstAsync(t => t.Code != "INT-001" && t.Code != "EXT-001" && t.IsExternal);
        // الرحلة الخارجية بسعر رحلة كاملة: لا سعر مقعد ولا بيع تذاكر (السعة تُنسخ من الحافلة للعرض فقط).
        Assert.Equal(0m, trip.TicketPrice);
        Assert.True(trip.IsExternal);
        Assert.Equal("نادي الصعيد", trip.ExtClientName);
        Assert.Equal("C-77", trip.ExtContractNo);
        Assert.Equal(2, trip.ExtStayNights);
        Assert.Equal(150m, trip.ExtOtherCost);
        Assert.True(trip.ExtRoundTrip);

        // تظهر في الشاشة المستقلة وفي شاشة الرحلة
        var list = await client.GetStringAsync("/ExternalTrips");
        Assert.Contains("نادي الصعيد", list);
        var details = await client.GetStringAsync("/Trips/Details/" + trip.Id);
        Assert.Contains("نادي الصعيد", details);
    }

    private static async Task<(int Bus, int Driver)> BusAndDriverAsync(WebApp app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var bus = await db.Buses.AsNoTracking().FirstAsync(b => b.Number == "EXT-BUS");
        var driver = await db.Drivers.AsNoTracking().FirstAsync(d => d.FullName == "سائق خارجي");
        return (bus.Id, driver.Id);
    }

    /// <summary>إزالة علامات الاتجاه المخفية حتى يُقارَن كود الرحلة كما يراه المستخدم.</summary>
    private static string Clean(string html)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(html, "[\u200E\u200F\u202A-\u202E\u2066-\u2069]", "");
        // شرطات لا تكسر السطر (تُستخدم في أكواد الرحلات) تُطبَّع إلى شرطة عادية.
        return t.Replace('\u2010', '-').Replace('\u2011', '-').Replace('\u2013', '-').Replace('\u2212', '-');
    }

    private static string Repo(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }
}
