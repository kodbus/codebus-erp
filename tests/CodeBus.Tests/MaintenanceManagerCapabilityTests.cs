using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل صلاحية «مسؤول الصيانة» (أمر المالك ٢٨ ديسمبر): صلاحية مستقلة تفتح شاشات الصيانة وحدها،
/// تُمنح استثناءً فرديًا فوق صلاحيات الدور بلا حذف شيء منها، ولا توسّع سلطة الحافلات والسائقين
/// ولا الخزينة ولا التذاكر المالية. والمنح والتعديل من المالك وحده.
/// </summary>
public class MaintenanceManagerCapabilityTests
{
    private static string Source(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "الاستثناء الفردي يفتح الصيانة ولا يوسّع الأسطول: موظف حجز يفتح الصيانة ويبقى بلا إدارة أسطول")]
    public void Grant_Opens_Maintenance_Only()
    {
        // موظف حجز بلا استثناء: لا صيانة ولا أسطول
        Assert.False(PermissionService.Can(Role.BookingClerk, null, Capability.ManageMaintenance));
        Assert.False(PermissionService.Can(Role.BookingClerk, null, Capability.ManageFleet));

        // بالاستثناء الفردي: الصيانة تُفتح
        var overrides = "+ManageMaintenance";
        Assert.True(PermissionService.Can(Role.BookingClerk, overrides, Capability.ManageMaintenance));

        // ولا تُفتح معها إدارة الأسطول ولا الخزينة ولا التذاكر المالية
        Assert.False(PermissionService.Can(Role.BookingClerk, overrides, Capability.ManageFleet));
        Assert.False(PermissionService.Can(Role.BookingClerk, overrides, Capability.ViewTreasury));
        Assert.False(PermissionService.Can(Role.BookingClerk, overrides, Capability.CreateTrip));

        // ولا تُحذف صلاحيات دوره: ما كان له يبقى
        Assert.True(PermissionService.Can(Role.BookingClerk, overrides, Capability.ViewTrips));
        Assert.True(PermissionService.Can(Role.BookingClerk, overrides, Capability.BookTicket)); // موظف الحجز يملكها بالأصل ولم تُحذف
    }

    [Fact(DisplayName = "المشرف: الصيانة بالاستثناء، والسحب يغلب المنح، والمالك لا يُقيَّد")]
    public void Supervisor_Grant_And_Deny_Wins()
    {
        Assert.False(PermissionService.Can(Role.Supervisor, null, Capability.ManageMaintenance));
        Assert.True(PermissionService.Can(Role.Supervisor, "+ManageMaintenance", Capability.ManageMaintenance));
        // سحب مع منح لنفس الصلاحية → السحب يغلب
        Assert.False(PermissionService.Can(Role.Supervisor, "+ManageMaintenance,-ManageMaintenance", Capability.ManageMaintenance));
        // المالك يملك كل شيء دائمًا
        Assert.True(PermissionService.Can(Role.Owner, null, Capability.ManageMaintenance));
        // المدير يملكها في المصفوفة (يدير الصيانة أصلًا)
        Assert.True(PermissionService.Can(Role.Manager, null, Capability.ManageMaintenance));
    }

    [Fact(DisplayName = "الربط: شاشات الصيانة تُحرس بـ«مسؤول الصيانة»، وشاشات الحافلات والسائقين تبقى «إدارة الأسطول»")]
    public void Actions_Are_Wired()
    {
        var fleet = Source("CodeBus.Web", "Controllers", "FleetController.cs");
        // شاشات الصيانة المفتوحة لمسؤول الصيانة
        foreach (var action in new[] { "SaveMaintenance", "OpenTicket", "TicketClose", "Preventive", "Tires", "Warranty", "MaintenanceReport" })
        {
            var idx = fleet.IndexOf("public async Task<IActionResult> " + action + "(", StringComparison.Ordinal);
            Assert.True(idx > 0, "الإجراء غير موجود: " + action);
            var before = fleet.Substring(Math.Max(0, idx - 220), 220);
            Assert.Contains("Capability.ManageMaintenance", before);
        }
        // شاشات بيانات الحافلات والسائقين تبقى على إدارة الأسطول
        foreach (var action in new[] { "AddBus", "UpdateBus", "ToggleBus", "AddDriver", "UpdateDriver", "ToggleDriver" })
        {
            var idx = fleet.IndexOf("public async Task<IActionResult> " + action + "(", StringComparison.Ordinal);
            Assert.True(idx > 0, "الإجراء غير موجود: " + action);
            var before = fleet.Substring(Math.Max(0, idx - 220), 220);
            Assert.Contains("Capability.ManageFleet", before);
            Assert.DoesNotContain("Capability.ManageMaintenance", before);
        }
        // شاشة الصلاحيات تمنحها للمالك وحده، والاسم العربي ظاهر
        var perms = Source("CodeBus.Web", "Controllers", "PermissionsController.cs");
        Assert.Contains("ManageMaintenance", perms);
        Assert.Contains("مسؤول الصيانة", perms);
        Assert.Contains("Capability.ManageUsers", perms);
    }
}
