using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: الفحص الذاتي بضغطة — يحفظ نتيجة كل شاشة (تعمل/خطأ) ويظهر ملخّصها
/// في بطاقة «حال النظام»، ولا يغيّر أي بيانات.
/// </summary>
public class SelfCheckTests
{
    [Fact(DisplayName = "الفحص الذاتي: يحفظ الشاشات ويحسب الإخفاقات، ويظهر في بطاقة حال النظام")]
    public async Task Saves_Result_And_Feeds_Status_Card()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var self = scope.ServiceProvider.GetRequiredService<SelfCheckService>();
        var status = scope.ServiceProvider.GetRequiredService<SystemStatusService>();

        var items = new List<SelfCheckService.Item>
        {
            new("/", "لوحة التحكم", 200, true, null),
            new("/Trips", "الرحلات", 200, true, null),
            new("/Fleet/Tracking", "ربط التتبع GPS", 500, false, "رمز 500")
        };
        var result = await self.SaveAsync(items);
        Assert.Equal(1, result.Failures);
        Assert.Contains("خطأ", result.Summary);

        var s = await status.GetAsync();
        Assert.NotNull(s.SelfCheckAtUtc);
        Assert.Equal(1, s.SelfCheckFailures);
        Assert.Contains("خطأ", s.SelfCheckResult);

        var last = await self.LastDetailsAsync();
        Assert.NotNull(last);
        Assert.Equal(3, last!.Count);
        Assert.Contains(last, i => i.Path == "/Fleet/Tracking" && !i.Ok);
    }

    [Fact(DisplayName = "الفحص الذاتي: قائمة الشاشات لا تتكرر، وكلها مسارات داخلية")]
    public void Screens_Are_Distinct_Internal_Paths()
    {
        var paths = SelfCheckService.Screens.Select(x => x.Path).ToList();
        Assert.Equal(paths.Count, paths.Distinct().Count());
        Assert.All(paths, p => Assert.StartsWith("/", p));
        Assert.Contains("/Shipments", paths);
        Assert.Contains("/ExternalTrips/Create", paths);
    }

    [Fact(DisplayName = "الفحص الذاتي محروس: الإجراء يحتاج صلاحية إدارة الأسطول (المالك والمدير)")]
    public void Run_Is_Guarded()
    {
        var action = typeof(CodeBus.Web.Controllers.SelfCheckController).GetMethod("Run",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(action);
        // الحارس على المتحكم نفسه (يغطي كل إجراءاته: Index و Run)
        var attrs = typeof(CodeBus.Web.Controllers.SelfCheckController)
            .GetCustomAttributes(typeof(CodeBus.Web.Infrastructure.RequireCapabilityAttribute), true);
        Assert.NotEmpty(attrs);
        Assert.False(Permissions.Has(Role.BookingClerk, Capability.ManageFleet));
        Assert.True(Permissions.Has(Role.Owner, Capability.ManageFleet));
    }
}
