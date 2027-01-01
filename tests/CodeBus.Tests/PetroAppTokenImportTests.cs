using System.Net;
using System.Net.Http.Json;
using System.Text;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل نقطة الاستيراد برمز (أمر main ٢٨ ديسمبر): بلا رمز صحيح ⇒ 401 ولا يُقرأ الملف،
/// والتكرار بالمرجع لا يُنشئ صفًّا ثانيًا، والترحيل التلقائي **مغلق افتراضيًا** ولا يفتحه إلا المالك.
/// </summary>
public class PetroAppTokenImportTests
{
    private const string Token = "TEST-IMPORT-TOKEN-1234567890";

    private static async Task<(WebApplicationFactory<Program> app, string token)> AppAsync()
    {
        var inner = new WebApp();
        var app = inner.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddSingleton(new PetroAppFetcher(new HttpClient(new ProbeHandler())))));
        // الرمز يُضبط مشفَّرًا كما يفعله البرنامج
        using var scope = app.Services.CreateScope();
        var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
        await creds.SaveAsync(null, null, Token, null);
        return (app, Token);
    }

    private sealed class ProbeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private const string OneBill = """
    {"bills":[{"billNumber":"55500001","branch":"codebus","plate":"ZZZ-000","fuelType":"Solar","fuelPrice":22.5,"liters":100,"cost":2250,"serviceFee":20.25,"driverName":"سائق","date":"2026-12-28"}]}
    """;

    private const string MappedBill = """
    {"bills":[{"billNumber":"55500002","branch":"codebus","plate":"GFH-734","fuelType":"Solar","fuelPrice":22.5,"liters":100,"cost":2250,"serviceFee":20.25,"driverName":"سائق","date":"2026-12-28"}]}
    """;

    [Fact(DisplayName = "استيراد برمز: بلا رمز ⇒ 401 ولا يُستورد شيء")]
    public async Task Without_Token_Is_Rejected()
    {
        var (app, _) = await AppAsync();
        await using var _a = app;
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://localhost")
        });
        var res = await client.PostAsync("/Petroapp/ImportToken", Body(OneBill));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact(DisplayName = "استيراد برمز: بالرمز ⇒ يُستورد مرة واحدة، والتكرار لا يُنشئ صفًّا ثانيًا، والترحيل التلقائي مغلق")]
    public async Task With_Token_Imports_Once_And_No_AutoPost_By_Default()
    {
        var (app, token) = await AppAsync();
        await using var _a = app;
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://localhost")
        });

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
            var office = new Office { Code = "TK", Name = "مكتب الرمز", IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            var owner = db.Users.First(u => u.Role == Role.Owner);
            owner.OfficeId = office.Id;
            await db.SaveChangesAsync();
        }

        async Task<HttpResponseMessage> Post(string body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/Petroapp/ImportToken") { Content = Body(body) };
            req.Headers.Add("X-Api-Key", token);
            return await client.SendAsync(req);
        }

        var first = await Post(OneBill);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadAsStringAsync();
        var firstJson = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(firstBody)!;
        Assert.True(firstJson["added"].ToString() == "1", "جسم الرد: " + firstBody);
        Assert.False(firstJson["autoPost"].GetBoolean());   // مغلق افتراضيًا

        // لا قيد محاسبي بلا فتح الترحيل التلقائي
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            Assert.Empty(await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(db.JournalEntries));
            Assert.Equal(1, await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.PetroAppFills));
        }

        // نفس المرجع مرة ثانية ⇒ مكرر، لا صف جديد
        var second = await Post(OneBill);
        var secondJson = await second.Content.ReadFromJsonAsync<Dictionary<string, object>>();
        Assert.Equal("1", secondJson!["duplicate"].ToString());
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            Assert.Equal(1, await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.PetroAppFills));
        }
    }

    [Fact(DisplayName = "استيراد برمز: عند فتح المالك للترحيل التلقائي يُرحّل بعد الاستيراد")]
    public async Task AutoPost_When_Owner_Enables_It()
    {
        var (app, token) = await AppAsync();
        await using var _a = app;
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://localhost")
        });

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
            var office = new Office { Code = "TA", Name = "مكتب الترحيل", IsActive = true, CreatedAtUtc = clock.UtcNow };
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            db.Buses.Add(new Bus { Number = "TA-1", PlateNumber = "GFH-734", SeatCapacity = 50, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow });
            var owner = db.Users.First(u => u.Role == Role.Owner);
            owner.OfficeId = office.Id;
            await db.SaveChangesAsync();
            await new SettingsService(db).SetAsync("petroapp.autoPost", "1");
        }

        // صف مسجّل سابقًا بلا حافلة (كما يصل من ملف)، ثم استيراد صف جديد مربوط
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
            db.PetroAppFills.Add(new PetroAppFill
            {
                InvoiceNumber = "55500001", PlateNumber = "GFH-734", Litres = 100m, Cost = 2250m, ServiceFee = 20.25m,
                PricePerLitre = 22.5m, FuelType = "Solar", AtUtc = clock.UtcNow, ImportedAtUtc = clock.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var req = new HttpRequestMessage(HttpMethod.Post, "/Petroapp/ImportToken") { Content = Body(MappedBill) };
        req.Headers.Add("X-Api-Key", token);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body3 = await res.Content.ReadAsStringAsync();
        var json = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(body3)!;
        Assert.True(json["autoPost"].GetBoolean(), body3);
        Assert.True(json["posted"].ToString() == "1", "الترحيل: " + body3);   // الصف المسجّل سابقًا بلا حافلة

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var fills = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(db.PetroAppFills);
            Assert.Equal(2, fills.Count);
            Assert.All(fills, f => Assert.NotNull(f.FuelLogId));
            var entry = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.Include(db.JournalEntries, e => e.Lines));
            Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        }
    }
}
