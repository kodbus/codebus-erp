using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على أمر المالك ٢٨ ديسمبر: لا تبويب «صيانة» في صفحة الأسطول،
/// وكل ما كان فيه (التذاكر، أنواع الأعطال، الفنيون، سجلات الصيانة) موجود في شاشة الصيانة.
/// </summary>
public class FleetMaintMoveTests
{
    private static string View(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Web", "Views", "Fleet");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    private static string Controller()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Web", "Controllers", "FleetController.cs");
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "صفحة الأسطول: لا تبويب صيانة ولا روابط إليه")]
    public void Fleet_Has_No_Maint_Tab()
    {
        var v = View("Index.cshtml");
        Assert.DoesNotContain("asp-route-tab=\"maint\"", v);
        Assert.DoesNotContain("tab == \"maint\"", v);
        Assert.DoesNotContain("نُقلت إدارة الأنواع ومددها", v);   // بطاقات الإشارة أُزيلت
        Assert.DoesNotContain("نُقلت إلى شاشة الصيانة (مصدر واحد", v);
        // تبويبا الأسطول والوقود باقيان
        Assert.Contains("asp-route-tab=\"buses\"", v);
        Assert.Contains("asp-route-tab=\"fuel\"", v);
    }

    [Fact(DisplayName = "شاشة الصيانة: تعرض قسم التذاكر والأنواع والفنيين المنقول")]
    public void Maintenance_Shows_Moved_Section()
    {
        var page = View("Maintenance.cshtml");
        Assert.Contains("_MaintCenter", page);
        var partial = View("_MaintCenter.cshtml");
        Assert.Contains("تذاكر الصيانة", partial);
        Assert.Contains("أنواع الأعطال والفنيون", partial);
        Assert.Contains("SaveTechnician", partial);
        Assert.Contains("SaveFaultType", partial);
        Assert.Contains("ticketBox", partial);
        Assert.Contains("سجلات الصيانة الدورية", partial);
    }

    [Fact(DisplayName = "الأسطول: طلب ?tab=maint يُحوَّل إلى شاشة الصيانة")]
    public void Old_Maint_Link_Redirects()
    {
        var c = Controller();
        Assert.Contains("if (tab == \"maint\") return Redirect(\"/Fleet/Maintenance\");", c);
        Assert.Contains("ViewData[\"FleetModel\"] = await BuildFleetViewAsync(\"maint\", null, ct);", c);
        Assert.DoesNotContain("tab is \"maint\" or \"fuel\"", c);
    }
}
