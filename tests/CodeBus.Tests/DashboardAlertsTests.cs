using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: نص تنبيهات الرئيسية وترتيبها وعتبتها كما في القديمة.</summary>
public class DashboardAlertsTests
{
    private static readonly DateTime Today = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Expiring_Bus_Licence_Renders_Exact_Old_Line()
    {
        var alerts = DashboardAlerts.Build(
            Today,
            new[] { new DashboardAlerts.BusRow(1, "736", new DateTime(2026, 12, 26), null) },
            Array.Empty<DashboardAlerts.DriverRow>(),
            Array.Empty<DashboardAlerts.MaintRow>());

        Assert.Single(alerts);
        Assert.Equal("⚠️ قارب على الانتهاء: رخصة الحافلة 736 (26/12/2026)", alerts[0]);
    }

    [Fact]
    public void Expired_Licence_Uses_The_Expired_Marker()
    {
        var alerts = DashboardAlerts.Build(
            Today,
            new[] { new DashboardAlerts.BusRow(1, "736", new DateTime(2026, 12, 1), null) },
            Array.Empty<DashboardAlerts.DriverRow>(),
            Array.Empty<DashboardAlerts.MaintRow>());

        Assert.Single(alerts);
        Assert.Equal("⛔ منتهي: رخصة الحافلة 736 (01/12/2026)", alerts[0]);
    }

    [Fact]
    public void Nothing_Within_Threshold_Renders_Nothing()
    {
        var alerts = DashboardAlerts.Build(
            Today,
            new[] { new DashboardAlerts.BusRow(1, "736", new DateTime(2027, 6, 1), new DateTime(2027, 6, 1)) },
            new[] { new DashboardAlerts.DriverRow("سائق", new DateTime(2027, 3, 1)) },
            Array.Empty<DashboardAlerts.MaintRow>());
        Assert.Empty(alerts);
    }

    [Fact]
    public void Order_Is_Bus_Licence_Then_Insurance_Then_Driver_Then_Maintenance()
    {
        var alerts = DashboardAlerts.Build(
            Today,
            new[] { new DashboardAlerts.BusRow(1, "736", new DateTime(2026, 12, 26), new DateTime(2026, 12, 28)) },
            new[] { new DashboardAlerts.DriverRow("حمدي", new DateTime(2026, 12, 30)) },
            new[] { new DashboardAlerts.MaintRow(1, new DateTime(2026, 12, 1), new DateTime(2027, 1, 10), "زيت") });

        Assert.Equal(4, alerts.Count);
        Assert.Contains("رخصة الحافلة 736", alerts[0]);
        Assert.Contains("تأمين الحافلة 736", alerts[1]);
        Assert.Contains("رخصة السائق حمدي", alerts[2]);
        Assert.Contains("صيانة قادمة للحافلة 736 (زيت)", alerts[3]);
    }
}
