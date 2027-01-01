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
/// قفل رابط ربط الجلسة (GET): رمز لمرة واحدة يتغيّر كل ساعة، ولا يُقبل رمز جلسة إلا إذا أثبت نفسه أمام البوابة.
/// السبب: وكيل التجديد يستطيع فتح رابط فقط — فلا مفتاح يُنقل ولا POST.
/// </summary>
public class PetroAppLinkCodeTests
{
    private sealed class ProbeHandler : HttpMessageHandler
    {
        public HttpStatusCode Code = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(Code)
            {
                Content = new StringContent("{\"status\":true,\"data\":{\"data\":[]}}", Encoding.UTF8, "application/json")
            });
    }

    private static WebApplicationFactory<Program> AppWith(HttpStatusCode code, out WebApp inner)
    {
        inner = new WebApp();
        return inner.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddSingleton(new PetroAppFetcher(new HttpClient(new ProbeHandler { Code = code })))));
    }

    private static async Task EnableSessionPathAsync(WebApplicationFactory<Program> app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
        await new SettingsService(db).SetAsync("petroapp.sessionEnabled", "1");
    }

    private static HttpClient Client(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://localhost")
    });

    [Fact(DisplayName = "رمز الربط: يتغيّر كل ساعة ويُستهلك مرة واحدة فقط")]
    public async Task Code_Rotates_Hourly_And_Is_Single_Use()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var link = new PetroAppLinkCode(new SettingsService(db), fx.Clock);

        var first = await link.CurrentAsync();
        Assert.False(string.IsNullOrWhiteSpace(first));
        Assert.Equal(first, await link.CurrentAsync());          // ثابت داخل الساعة

        Assert.True(await link.TryConsumeAsync(first));
        Assert.False(await link.TryConsumeAsync(first));         // مرة واحدة فقط
        Assert.NotEqual(first, await link.CurrentAsync());       // رمز جديد بعد الاستهلاك

        ((FixedClock)fx.Clock).UtcNow = fx.Clock.UtcNow.AddMinutes(61);
        var rotated = await link.CurrentAsync();
        Assert.NotEqual(first, rotated);
    }

    [Fact(DisplayName = "تشخيص: رمز مولَّد في اتصال يُقرأ من اتصال آخر (نفس القاعدة)")]
    public async Task Code_Written_In_One_Connection_Is_Read_In_Another()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        string code;
        await using (var db1 = await fx.CreateAsync())
            code = await new PetroAppLinkCode(new SettingsService(db1), fx.Clock).CurrentAsync();
        await using (var db2 = fx.NewContext())
        {
            var link2 = new PetroAppLinkCode(new SettingsService(db2), fx.Clock);
            var read = await link2.CurrentAsync();
            Assert.Equal(code, read);
            Assert.True(await link2.TryConsumeAsync(code), $"الرمز {code} لم يُستهلك من الاتصال الثاني");
        }
    }

    [Fact(DisplayName = "رابط الربط: رمز غير صالح ⇒ 401 ولا يُخزَّن شيء")]
    public async Task Bad_Code_Is_Rejected()
    {
        var app = AppWith(HttpStatusCode.OK, out var inner);
        await using var _i = inner;
        await EnableSessionPathAsync(app);
        using var client = Client(app);
        var res = await client.GetAsync("/Petroapp/Session/WRONGCODE?t=SOME-TOKEN&f=FP");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        using var scope = app.Services.CreateScope();
        var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
        Assert.False((await creds.GetSessionAsync()).HasToken);
    }

    [Fact(DisplayName = "رابط الربط: رمز جلسة ترفضه البوابة ⇒ 401 ولا يُخزَّن")]
    public async Task Rejected_Token_Is_Not_Stored()
    {
        var app = AppWith(HttpStatusCode.Unauthorized, out var inner);
        await using var _i = inner;
        await EnableSessionPathAsync(app);
        using var client = Client(app);
        using var scope = app.Services.CreateScope();
        var link = scope.ServiceProvider.GetRequiredService<PetroAppLinkCode>();
        var code = await link.CurrentAsync();

        var res = await client.GetAsync($"/Petroapp/Session/{code}?t=BAD-TOKEN&f=FP");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
        Assert.False((await creds.GetSessionAsync()).HasToken);
    }

    [Fact(DisplayName = "رابط الربط: الرمز يُقرأ من صفحة المالك، ويُقبل مرة واحدة ثم يُرفض")]
    public async Task Good_Flow_Stores_Session_Once()
    {
        var app = AppWith(HttpStatusCode.OK, out var inner);
        await using var _i = inner;
        await EnableSessionPathAsync(app);

        // ١) المالك يفتح صفحته ويقرأ رمز الربط الظاهر فيها (كما يفعل الوكيل)
        using var owner = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true, HandleCookies = true, BaseAddress = new Uri("https://localhost")
        });
        var loginHtml = await owner.GetStringAsync("/Account/Login");
        var token = System.Text.RegularExpressions.Regex.Match(loginHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        await owner.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "owner", ["Password"] = "Owner@2026", ["ReturnUrl"] = "", ["__RequestVerificationToken"] = token
        }));
        var page = await owner.GetStringAsync("/Petroapp?tab=link");
        var m = System.Text.RegularExpressions.Regex.Match(page, @"/Petroapp/Session/([A-Fa-f0-9]{6,})");
        Assert.True(m.Success, "رمز الربط غير ظاهر في صفحة المالك");
        var code = m.Groups[1].Value;

        // ٢) الوكيل يفتح الرابط برمز جلسة صالح (البوابة الوهمية ترجع 200)
        using var anon = Client(app);
        var res = await anon.GetAsync($"/Petroapp/Session/{code}?t=GOOD-TOKEN&f=FP-9");
        var html = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"حالة {res.StatusCode} · رمز {code}");
        Assert.Contains("تم ربط الجلسة", html);
        Assert.DoesNotContain("GOOD-TOKEN", html);

        using var scope = app.Services.CreateScope();
        var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
        var s = await creds.GetSessionAsync();
        Assert.True(s.HasToken);
        Assert.Equal("FP-9", s.Fingerprint);

        // ٣) الرابط لا يعمل ثانيًا
        var again = await anon.GetAsync($"/Petroapp/Session/{code}?t=GOOD-TOKEN&f=FP-9");
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
    }
}
