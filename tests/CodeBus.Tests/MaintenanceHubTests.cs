using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل أمر المالك ٢٨ ديسمبر: «الصيانة كلها داخل شاشة الصيانة». بند واحد في القائمة اسمه «الصيانة»،
/// وداخلها شريط تبويبات بالترتيب المطلوب: اليوم · الوقائية · الإطارات · الضمان · القطع والشراء ·
/// البلاغات · الورش · التقرير · التوقفات. ولا بنود صيانة متفرقة في القائمة.
/// </summary>
public class MaintenanceHubTests
{
    private static string Source(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path)).Replace("\r", "");
    }

    [Fact(DisplayName = "شريط تبويبات الصيانة الأربعة عشر بترتيبه، وكل شاشة صيانة تعرضه")]
    public void Tabs_In_Order_And_Included()
    {
        var tabs = Source("CodeBus.Web", "Views", "Shared", "_MaintTabs.cshtml");
        // ترتيب الشريط المعتمد بعد الزيادات التي أمر بها المالك (٢٩ ديسمبر):
        // أُضيفت تذاكر الصيانة والمواعيد الدورية وقائمة الفحص والفنيون والأعطال والإعدادات،
        // فصار الشريط أربعة عشر تبويبًا بهذا الترتيب. لا يُعاد إلى التسعة، ولا يُحذف تبويب.
        var order = new[]
        {
            "اليوم", "تذاكر الصيانة", "البلاغات", "الضمان", "المواعيد الدورية",
            "الوقائية", "الإطارات", "قائمة الفحص", "الفنيون والأعطال", "الورش",
            "القطع والشراء", "التقرير", "التوقفات", "الإعدادات"
        };
        var last = -1;
        foreach (var label in order)
        {
            var i = tabs.IndexOf("\"" + label + "\"", StringComparison.Ordinal);
            Assert.True(i > last, "التبويب مفقود أو خارج الترتيب: " + label);
            last = i;
        }

        foreach (var view in new[] { "Preventive", "Tires", "Warranty", "Economics", "MaintenanceReport", "Maintenance" })
        {
            var s = Source("CodeBus.Web", "Views", "Fleet", view + ".cshtml");
            Assert.Contains("_MaintTabs", s);
        }
        Assert.Contains("_MaintTabs", Source("CodeBus.Web", "Views", "Parts", "PurchaseRequest.cshtml"));
        Assert.Contains("_MaintTabs", Source("CodeBus.Web", "Views", "Fleet", "Report.cshtml"));
        // أمر المالك ٢٩ ديسمبر (298458613): شريط الصيانة مكانه شاشة الصيانة فقط —
        // أُزيل من /Fleet/Tracking (صفحة ربط التتبع GPS) وبقي في كل شاشات الصيانة أعلاه.
        Assert.DoesNotContain("_MaintTabs", Source("CodeBus.Web", "Views", "Fleet", "Tracking.cshtml"));
    }

    [Fact(DisplayName = "بند واحد في القائمة: «الصيانة» → /Fleet/Maintenance، ولا بنود متفرقة")]
    public void Single_Sidebar_Entry()
    {
        var layout = Source("CodeBus.Web", "Views", "Shared", "_Layout.cshtml");
        Assert.Contains("asp-action=\"Maintenance\"", layout);
        Assert.Contains(">الصيانة</a>", layout);
        foreach (var scattered in new[] { ">الصيانة الوقائية</a>", ">ضمان القطع</a>", ">طلب شراء قطع</a>", ">بلاغ عطل</a>", ">اقتصاديات الأسطول</a>" })
            Assert.DoesNotContain(scattered, layout);
    }

    [Fact(DisplayName = "تبويب «اليوم» يعرض المؤشرات السبعة")]
    public void Today_Tab_Has_Kpis()
    {
        var view = Source("CodeBus.Web", "Views", "Fleet", "Maintenance.cshtml");
        foreach (var kpi in new[] { "جاهزية الأسطول", "حافلات متوقفة الآن", "تذاكر مفتوحة", "متأخر (وقائية)", "يستحق هذا الأسبوع", "إطارات مستحقة", "قطع تحت الحد" })
            Assert.Contains(kpi, view);
        var controller = Source("CodeBus.Web", "Controllers", "FleetController.cs");
        Assert.Contains("public async Task<IActionResult> Maintenance(", controller);
    }
}
