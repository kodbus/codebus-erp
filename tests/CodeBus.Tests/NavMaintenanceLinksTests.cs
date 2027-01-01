using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل ٢٨ ديسمبر (محدَّث بأمر المالك لاحقًا): بعد أن طلب «الصيانة كلها داخل شاشة الصيانة»،
/// صار في القائمة بند واحد اسمه «الصيانة» يفتح الشاشة الموحّدة، وكل شاشات الصيانة تُفتح من شريط
/// التبويبات داخلها — لا بنود متفرقة في القائمة.
/// </summary>
public class NavMaintenanceLinksTests
{
    private static string Source(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path)).Replace("\r", "");
    }

    [Fact(DisplayName = "بند «الصيانة» الواحد يفتح الشاشة الموحّدة، وشريط التبويبات يوصل لكل شاشة صيانة")]
    public void Single_Entry_With_Tab_Links()
    {
        var layout = Source("CodeBus.Web", "Views", "Shared", "_Layout.cshtml");
        Assert.Contains("asp-action=\"Maintenance\"", layout);
        Assert.Contains(">الصيانة</a>", layout);

        var tabs = Source("CodeBus.Web", "Views", "Shared", "_MaintTabs.cshtml");
        foreach (var url in new[] { "/Fleet/Maintenance", "/Fleet/Preventive", "/Fleet/Tires", "/Fleet/Warranty",
                                    "/Parts/PurchaseRequest", "/Fleet/Report", "/Fleet/Economics",
                                    "/Fleet/MaintenanceReport", "/Fleet/Tracking" })
            Assert.Contains(url, tabs);
    }
}
