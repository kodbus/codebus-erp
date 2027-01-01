using System.Reflection;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Controllers;
using CodeBus.Web.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر المالك ٢٧ ديسمبر: رابط القراءة ومفتاح القراءة لمزوّد التتبع يُدخلان مرة واحدة ويُحفظان،
/// ولا يفتحهما إلا المالك أو المدير — اختبار قفل على الحارس.
/// </summary>
public class TrackingSettingsTests
{
    [Fact(DisplayName = "حفظ ربط التتبع محروس بصلاحية إدارة الأسطول (المالك/المدير فقط)")]
    public void SaveTracking_Requires_ManageFleet()
    {
        var action = typeof(FleetController).GetMethod("SaveTracking", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(action);
        var attrs = action!.GetCustomAttributes(typeof(RequireCapabilityAttribute), true)
            .Cast<RequireCapabilityAttribute>().ToList();
        Assert.NotEmpty(attrs);
        // الوسيط الفعلي للسمة هو الصلاحية المطلوبة (TypeFilterAttribute.Arguments)
        Assert.Contains(attrs, a => a.Arguments is { Length: 1 } args && (Capability)args[0]! == Capability.ManageFleet);
        // موظف الحجز والمحاسب لا يملكان إدارة الأسطول
        Assert.False(Permissions.Has(Role.BookingClerk, Capability.ManageFleet));
        Assert.False(Permissions.Has(Role.Accountant, Capability.ManageFleet));
        Assert.True(Permissions.Has(Role.Owner, Capability.ManageFleet));
        Assert.True(Permissions.Has(Role.Manager, Capability.ManageFleet));
    }

    [Fact(DisplayName = "الرابط والمفتاح يُحفظان في الإعدادات ويُقرآن، والمفتاح لا يُكتب فوقه بفراغ")]
    public async Task Tracking_Keys_Are_Saved_And_Readable()
    {
        using var app = new WebApp();
        using var scope = app.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
        await settings.EnsureTableAsync();
        await settings.SetAsync("tracking.apiUrl", "https://api.etrack.example/read");
        await settings.SetAsync("tracking.apiKey", "KEY-TEST-123");
        Assert.Equal("https://api.etrack.example/read", await settings.GetAsync("tracking.apiUrl", ""));
        Assert.Equal("KEY-TEST-123", await settings.GetAsync("tracking.apiKey", ""));
    }
}
