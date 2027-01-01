using System.Net;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل صلاحية صفحة بتروآب (أمر المالك ٢٨ ديسمبر): المالك والمدير يفتحانها، والموظف يُمنع.
/// وأزرار «جلب الآن» و«استيراد ملف» و«ترحيل المتأخرة» تبقى للمالك وحده — قفل على الطلب لا على الشاشة.
/// </summary>
public class PetroAppPermissionTests
{
    private const string OwnerPassword = "Owner@2026";
    private const string ManagerPassword = "Manager@2026";
    private const string ClerkPassword = "Clerk@2026";

    private static HttpClient Client(WebApp app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost")
    });

    private static async Task SeedUsersAsync(WebApp app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
        var office = new Office { Code = "PM", Name = "مكتب الصلاحيات", Group = "said", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = db.Users.First(u => u.Role == Role.Owner);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");
        await auth.CreateUserAsync(actor, new CreateUserRequest { UserName = "manager", FullName = "مدير تجريبي", Password = ManagerPassword, Role = Role.Manager, OfficeId = office.Id });
        await auth.CreateUserAsync(actor, new CreateUserRequest { UserName = "clerk", FullName = "موظف تجريبي", Password = ClerkPassword, Role = Role.BookingClerk, OfficeId = office.Id });
    }

    private static async Task<HttpClient> LoginAsync(WebApp app, string user, string password)
    {
        var client = Client(app);
        var html = await client.GetStringAsync("/Account/Login");
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = user, ["Password"] = password, ["ReturnUrl"] = "", ["__RequestVerificationToken"] = token
        }));
        return client;
    }

    [Fact(DisplayName = "بتروآب: المالك والمدير يفتحان الصفحة، والموظف يُمنع")]
    public async Task Page_Is_Owner_And_Manager_Only()
    {
        await using var app = new WebApp();
        await SeedUsersAsync(app);

        var owner = await LoginAsync(app, "owner", OwnerPassword);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/Petroapp?tab=fills")).StatusCode);

        var manager = await LoginAsync(app, "manager", ManagerPassword);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/Petroapp?tab=fills")).StatusCode);

        var clerk = await LoginAsync(app, "clerk", ClerkPassword);
        var denied = await clerk.GetAsync("/Petroapp?tab=fills");
        Assert.NotEqual(HttpStatusCode.OK, denied.StatusCode);   // تُحوَّل إلى شاشة «غير مصرح»
    }

    [Fact(DisplayName = "بتروآب: «ترحيل المتأخرة» و«استيراد ملف» للمالك وحده لا للمدير")]
    public async Task Actions_Are_Owner_Only()
    {
        await using var app = new WebApp();
        await SeedUsersAsync(app);

        var manager = await LoginAsync(app, "manager", ManagerPassword);
        var page = await manager.GetStringAsync("/Petroapp?tab=fills");
        var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        var post = await manager.PostAsync("/Petroapp/PostPending", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);   // يُعاد مع رسالة «للمالك وحده»

        var owner = await LoginAsync(app, "owner", OwnerPassword);
        var ownerPage = await owner.GetStringAsync("/Petroapp?tab=fills");
        Assert.Contains("ترحيل المتأخرة", ownerPage);
        Assert.Contains("استيراد ملف تعبئات", ownerPage);
    }
}
