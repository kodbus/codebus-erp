using System.Net;
using System.Text;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل دفع جلسة بتروآب بلا مفتاح: **الرمز نفسه هو إثبات الهوية**.
/// لا يُخزَّن رمز إلا إذا أثبت نفسه أمام البوابة (200 على فواتير اليوم)، ويُرفض بلا تخزين عند 401،
/// والرد لا يحمل أي سرّ، وحدّ المحاولات ٢٠ في الساعة لكل مصدر.
/// </summary>
public class PetroAppPushTests
{
    private sealed class ProbeHandler : HttpMessageHandler
    {
        public HttpStatusCode Code = HttpStatusCode.OK;
        public string Body = "{\"status\":true,\"data\":{\"data\":[]}}";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(Code) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
    }

    private static WebApplicationFactory<Program> AppWith(HttpStatusCode code)
    {
        var inner = new WebApp();
        return inner.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddSingleton(new PetroAppFetcher(new HttpClient(new ProbeHandler { Code = code })))));
    }

    private static HttpClient Client(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = false,
        BaseAddress = new Uri("https://localhost")
    });

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>مسار الجلسة معطّل افتراضيًا بقرار main — الاختبارات تُشغّله لتقفل سلوكه إن أُعيد تفعيله.</summary>
    private static async Task EnableSessionPathAsync(WebApplicationFactory<Program> app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
        await new SettingsService(db).SetAsync("petroapp.sessionEnabled", "1");
    }

    [Fact(DisplayName = "بتروآب: مسار الجلسة معطّل افتراضيًا (الاستيراد من ملف JSON)")]
    public async Task Session_Path_Is_Disabled_By_Default()
    {
        await using var app = AppWith(HttpStatusCode.OK);
        using var client = Client(app);
        var res = await client.PostAsync("/Petroapp/PushSession", Json("{\"token\":\"T\",\"fingerprint\":\"F\"}"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
    }

    [Fact(DisplayName = "بتروآب: رمز لا يثبت نفسه (401) لا يُخزَّن إطلاقًا")]
    public async Task Invalid_Token_Is_Rejected_And_Not_Stored()
    {
        await using var app = AppWith(HttpStatusCode.Unauthorized);
        await EnableSessionPathAsync(app);
        using var client = Client(app);
        var res = await client.PostAsync("/Petroapp/PushSession", Json("{\"token\":\"BAD-TOKEN\",\"fingerprint\":\"FP\"}"));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("BAD-TOKEN", text);

        using var scope = app.Services.CreateScope();
        var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
        var s = await creds.GetSessionAsync();
        Assert.False(s.HasToken);
    }

    [Fact(DisplayName = "بتروآب: رمز أثبت نفسه (200) يُخزَّن، والرد بلا أي سرّ")]
    public async Task Valid_Token_Is_Stored_And_Response_Has_No_Secret()
    {
        await using var app = AppWith(HttpStatusCode.OK);
        await EnableSessionPathAsync(app);
        using var client = Client(app);
        var res = await client.PostAsync("/Petroapp/PushSession", Json("{\"token\":\"GOOD-TOKEN-123\",\"fingerprint\":\"FP-1\"}"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("GOOD-TOKEN-123", text);
        Assert.Contains("sessionValid", text);

        using var scope = app.Services.CreateScope();
        var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
        var s = await creds.GetSessionAsync();
        Assert.True(s.HasToken);
        Assert.Equal("GOOD-TOKEN-123", s.Token);
        Assert.Equal("FP-1", s.Fingerprint);
    }

    [Fact(DisplayName = "بتروآب: حدّ ٢٠ محاولة دفع في الساعة لكل مصدر")]
    public void Rate_Limit_Is_20_Per_Hour()
    {
        var limiter = new PushRateLimiter();
        var t = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < PushRateLimiter.MaxPerHour; i++)
            Assert.True(limiter.Allow("1.2.3.4", t.AddMinutes(i)), $"المحاولة {i + 1} يجب أن تُقبل");
        Assert.False(limiter.Allow("1.2.3.4", t.AddMinutes(21)));
        Assert.True(limiter.Allow("5.6.7.8", t.AddMinutes(22)));          // مصدر آخر لا يُحجب
        Assert.True(limiter.Allow("1.2.3.4", t.AddHours(2)));            // انزلقت الساعة
    }

    [Fact(DisplayName = "بتروآب: الرمز والبصمة يُمسحان من الإعدادات عند الانتهاء")]
    public async Task ClearSession_Removes_Secrets_From_Settings()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        var creds = new PetroAppCredentials(settings, DataProtectionProvider.Create("codebus-tests"));
        await creds.SaveSessionAsync("T", "F", "C", default);
        Assert.True((await creds.GetSessionAsync()).HasToken);

        await creds.ClearSessionAsync();
        var after = await creds.GetSessionAsync();
        Assert.False(after.HasToken);
        Assert.False(after.HasFingerprint);
        var raw = await settings.AllAsync();
        Assert.False(raw.ContainsKey(PetroAppCredentials.TokenKey));
        Assert.False(raw.ContainsKey(PetroAppCredentials.FingerprintKey));
    }
}
