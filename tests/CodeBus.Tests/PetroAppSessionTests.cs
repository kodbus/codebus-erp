using System.Net;
using System.Text;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل جلسة بتروآب: الجلسة (رمز Bearer + بصمة الجهاز + كوكيز) تُخزَّن **مشفَّرة** ولا تُعرض،
/// والجالب لا يرسل طلبًا بلا رمز، ويرسل الترويسات الثلاث إلى نقطة الفواتير الحقيقية.
/// سبب القفل: الدخول البرمجي بالكلمة مستحيل — البوابة ترفضه من الخادم بلا reCAPTCHA (422)،
/// فالجلسة تُدفع من مسار إداري بمفتاح الدفع، والمالك لا يلمس كوكيز ولا يفتح البوابة.
/// </summary>
public class PetroAppSessionTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public string Body = "{\"status\":true,\"data\":{\"data\":[{\"invoice_number\":\"11140794\",\"car_number\":\"GFH-734\",\"quantity\":157.3,\"total\":3539.25,\"created_at\":\"2026-12-28T09:10:00Z\"}]}}";
        public HttpStatusCode Code = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(new HttpResponseMessage(Code)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact(DisplayName = "بتروآب: الجلسة تُحفظ مشفَّرة ولا تُقرأ نصًّا من الإعدادات")]
    public async Task Session_Is_Stored_Encrypted()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var settings = new SettingsService(db);
        var creds = new PetroAppCredentials(settings, DataProtectionProvider.Create("codebus-tests"));

        await creds.SaveSessionAsync("BEARER-SECRET-123", "FP-SECRET-456", "laravel_session=abc", default);

        var raw = await settings.AllAsync();
        Assert.True(raw.ContainsKey(PetroAppCredentials.TokenKey));
        Assert.DoesNotContain("BEARER-SECRET-123", raw[PetroAppCredentials.TokenKey]);
        Assert.DoesNotContain("laravel_session=abc", raw[PetroAppCredentials.CookieKey]);

        var s = await creds.GetSessionAsync();
        Assert.True(s.HasToken);
        Assert.True(s.HasFingerprint);
        Assert.True(s.HasCookies);
        Assert.Equal("BEARER-SECRET-123", s.Token);
        Assert.Equal("FP-SECRET-456", s.Fingerprint);
    }

    [Fact(DisplayName = "بتروآب: بلا رمز دخول لا يُرسل الجالب أي طلب ويعلن الحاجة لجلسة")]
    public async Task Fetch_Without_Token_Does_Not_Call_Network()
    {
        var handler = new FakeHandler();
        var fetcher = new PetroAppFetcher(new HttpClient(handler));
        var r = await fetcher.FetchAsync(null, "FP", "c=1", new DateTime(2026, 12, 28));
        Assert.False(r.Ok);
        Assert.True(r.NeedsSession);
        Assert.Null(handler.Last);          // لم يخرج أي طلب
    }

    [Fact(DisplayName = "بتروآب: الجالب يرسل Bearer وبصمة الجهاز والكوكيز إلى /dashboard_api/bills")]
    public async Task Fetch_Sends_Real_Headers_And_Parses_Json()
    {
        var handler = new FakeHandler();
        var fetcher = new PetroAppFetcher(new HttpClient(handler));
        var day = new DateTime(2026, 12, 28);
        var r = await fetcher.FetchAsync("TOKEN-X", "FP-X", "laravel_session=abc", day);
        Assert.True(r.Ok, r.Error);

        var req = handler.Last!;
        // أمر المالك ٢٨ ديسمبر: نطاق الاستيراد «أمس واليوم» حتى لا تفوت فاتورة بعد منتصف الليل.
        Assert.Equal("https://app.petroappeg.com/dashboard_api/bills?dates=2026/12/27-2026/12/28", req.RequestUri!.ToString());
        Assert.Equal("Bearer TOKEN-X", req.Headers.GetValues("Authorization").Single());
        Assert.Equal("FP-X", req.Headers.GetValues("finger-print").Single());
        Assert.Contains("laravel_session=abc", req.Headers.GetValues("Cookie").Single());

        var rows = PetroAppFetcher.ParseJson(r.Html);
        Assert.Single(rows);
        Assert.Equal("11140794", rows[0].Invoice);
        Assert.Equal("GFH-734", rows[0].Plate);
        Assert.Equal(157.3m, rows[0].Litres);
        Assert.Equal(3539.25m, rows[0].Cost);
    }

    [Fact(DisplayName = "بتروآب: 401 من البوابة يوقف المهمة ويطلب جلسة جديدة")]
    public async Task Fetch_401_Needs_Session()
    {
        var handler = new FakeHandler { Code = HttpStatusCode.Unauthorized, Body = "{\"status\":false,\"message\":\"Unauthorized\"}" };
        var fetcher = new PetroAppFetcher(new HttpClient(handler));
        var r = await fetcher.FetchAsync("TOKEN-X", null, null, new DateTime(2026, 12, 28));
        Assert.False(r.Ok);
        Assert.True(r.NeedsSession);
        Assert.Equal(401, r.Status);
        Assert.Empty(PetroAppFetcher.ParseJson(r.Html));
    }
}
