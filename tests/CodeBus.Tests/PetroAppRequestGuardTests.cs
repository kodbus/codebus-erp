using System.Net;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على مستوى **الطلب** لا الخدمة: نقاط الدفع الآلية في بتروآب لا تُحوَّل إلى صفحة الدخول.
/// عطب حقيقي وقع: حارس الصلاحيات كان يتجاهل [AllowAnonymous] فترجع النقاط 302 إلى /Account/Login
/// بدل 401/503، أي أن «نقطة الدفع بمفتاح» كانت معطّلة تمامًا مع أن اختبارات الخدمة خضراء.
/// </summary>
public class PetroAppRequestGuardTests
{
    private static HttpClient Anon(WebApp app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = false,
        BaseAddress = new Uri("https://localhost")
    });

    [Theory(DisplayName = "بتروآب: نقاط الدفع لا ترجع تحويلًا لصفحة الدخول (لا 302)")]
    [InlineData("/Petroapp/Import", "POST")]
    [InlineData("/Petroapp/PushSession", "POST")]
    [InlineData("/Petroapp/SessionStatus", "GET")]
    public async Task Payment_Endpoints_Are_Reachable_Without_Login(string path, string method)
    {
        await using var app = new WebApp();
        using var client = Anon(app);
        using var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
            req.Content = new StringContent("{\"fills\":[]}", System.Text.Encoding.UTF8, "application/json");
        req.Headers.Add("X-Api-Key", "wrong-key");
        var res = await client.SendAsync(req);

        Assert.NotEqual(HttpStatusCode.Redirect, res.StatusCode);
        Assert.NotEqual(HttpStatusCode.Found, res.StatusCode);
        var code = (int)res.StatusCode;
        // PushSession صار يقبل بلا مفتاح (الرمز نفسه إثبات الهوية)، فجسم بلا رمز ⇒ 400.
        Assert.True(code is 400 or 401 or 503, $"توقّعنا 400/401/503 (لا تحويل ولا دخول) لكن وصل {code} لـ {path}");
    }

    [Fact(DisplayName = "بتروآب: الفاصل ١٥ دقيقة نهارًا وساعة ليلًا")]
    public void Interval_Is_15_Day_60_Night()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), PetroAppStateService.IntervalFor(new DateTime(2026, 12, 28, 10, 0, 0)));
        Assert.Equal(TimeSpan.FromMinutes(15), PetroAppStateService.IntervalFor(new DateTime(2026, 12, 28, 23, 30, 0)));
        Assert.Equal(TimeSpan.FromMinutes(60), PetroAppStateService.IntervalFor(new DateTime(2026, 12, 28, 2, 0, 0)));
        Assert.Equal(TimeSpan.FromMinutes(60), PetroAppStateService.IntervalFor(new DateTime(2026, 12, 28, 5, 59, 0)));
    }

    [Fact(DisplayName = "بتروآب: التوقف وحده يمنع المحاولة — والليل لا يُمنع كله")]
    public void Halt_Blocks_But_Night_Does_Not()
    {
        var s = new PetroAppState();
        Assert.True(PetroAppStateService.MayRun(s, new DateTime(2026, 12, 28, 2, 0, 0)));
        s.Halted = true;
        Assert.False(PetroAppStateService.MayRun(s, new DateTime(2026, 12, 28, 10, 0, 0)));
    }
}
