using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل ضد عيب ٢٨ ديسمبر: «الأسطول» و«الصيانة» كانا يُضيئان معًا في الشريط الجانبي.
/// القاعدة: لكل إجراء في متحكم Fleet يُضاء زر واحد بالضبط — لا صفر ولا اثنان.
/// </summary>
public class NavActiveTests
{
    [Theory]
    [InlineData("Index")]
    [InlineData("Maintenance")]
    [InlineData("Preventive")]
    [InlineData("Tires")]
    [InlineData("Warranty")]
    [InlineData("MaintenanceReport")]
    [InlineData("Report")]
    [InlineData("Economics")]
    [InlineData("BusCard")]
    [InlineData("WorkOrder")]
    [InlineData("Documents")]
    [InlineData("Tracking")]
    [InlineData("Details")]
    [InlineData("Create")]
    public void ExactlyOneFleetButtonLights(string action)
    {
        var fleet = NavActive.IsFleet("Fleet", action);
        var maint = NavActive.IsMaintenance("Fleet", action);
        Assert.True(fleet ^ maint, $"action '{action}': fleet={fleet}, maint={maint} — يجب أن يُضاء زر واحد فقط");
    }

    [Fact]
    public void FleetIndexLightsFleetOnly()
    {
        Assert.True(NavActive.IsFleet("Fleet", "Index"));
        Assert.False(NavActive.IsMaintenance("Fleet", "Index"));
    }

    [Fact]
    public void BusCardAndWorkOrderStayUnderFleet()
    {
        // سلوك ما قبل الإصلاح محفوظ: كارت الحافلة وأمر الشغل يضاءان تحت «الأسطول».
        Assert.True(NavActive.IsFleet("Fleet", "BusCard"));
        Assert.True(NavActive.IsFleet("Fleet", "WorkOrder"));
        Assert.False(NavActive.IsMaintenance("Fleet", "BusCard"));
    }

    [Fact]
    public void MaintenanceLightsMaintenanceOnly()
    {
        Assert.True(NavActive.IsMaintenance("Fleet", "Maintenance"));
        Assert.False(NavActive.IsFleet("Fleet", "Maintenance"));
    }

    [Theory]
    [InlineData("Tickets")]
    [InlineData("Treasury")]
    [InlineData("Operations")]
    [InlineData("Home")]
    public void OtherControllersLightNeither(string controller)
    {
        Assert.False(NavActive.IsFleet(controller, "Index"));
        Assert.False(NavActive.IsMaintenance(controller, "Maintenance"));
    }
}
