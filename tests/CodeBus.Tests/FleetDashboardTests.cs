using CodeBus.Core.Domain;
using CodeBus.Web.Models;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ١٨: أرقام لوحة الأسطول (نظرة واحدة) تُحسب من البيانات المعروضة نفسها.</summary>
public class FleetDashboardTests
{
    [Fact(DisplayName = "لوحة الأسطول: عدّاد الحافلات النشطة والتنبيهات المتأخرة")]
    public void Dashboard_counters_are_computed_from_the_view_data()
    {
        var buses = new List<Bus>
        {
            new() { Id = 1, Number = "2616", IsActive = true },
            new() { Id = 2, Number = "2729", IsActive = true },
            new() { Id = 3, Number = "481", IsActive = false }
        };
        var alerts = new List<FleetAlertRow>
        {
            new("مستند", "حافلة 2616", "رخصة حافلة", "منتهية", "منذ ٣ أيام", true),
            new("مستند", "حافلة 2729", "تأمين حافلة", "تنتهي قريبًا", "بعد ١٠ أيام", false),
            new("صيانة", "حافلة 2616", "تغيير زيت", "مستحقة", "—", false),
            new("مخزون", "", "فلتر", "تحت الحد", "—", true)
        };
        var vm = new FleetViewModel { Buses = buses, Alerts = alerts };

        Assert.Equal(2, vm.BusesActive);
        Assert.Equal(3, vm.Buses.Count);
        Assert.Equal(2, vm.AlertsLate);
        Assert.Equal(2, vm.Alerts.Count(a => a.Kind == "مستند"));
        Assert.Equal(1, vm.Alerts.Count(a => a.Kind is "صيانة" or "كيلومترات"));
        Assert.Equal(1, vm.Alerts.Count(a => a.Kind == "مخزون"));
    }
}
