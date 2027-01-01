using System.IO;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل شاشة الصيانة (أمر المالك ٢٨ ديسمبر): أربعة عشر تبويبًا ظاهرًا بترتيب العمل،
/// وست صفحات داخل شاشة الصيانة كل واحدة على مسارها (?page=N)، ولا صفحة داخل صفحة.
/// </summary>
public class MaintSixPagesTests
{
    private static string ReadView(string folder, string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "CodeBus.Web", "Views", folder, name));
    }

    [Fact(DisplayName = "ست صفحات مرقّمة بترتيب سير العمل داخل شاشة الصيانة")]
    public void Six_Numbered_Pages_In_Workflow_Order()
    {
        var view = ReadView("Fleet", "Maintenance.cshtml");
        for (var n = 1; n <= 6; n++) Assert.Contains($"@if (page == {n})", view);
        Assert.DoesNotContain("@if (page == 7)", view);
        Assert.Contains("<partial name=\"_MaintTabs\" />", view);
        // لا بطاقات روابط فرعية ولا «الخطوة التالية» بعد أمر المالك بإلغاء التداخل
        Assert.DoesNotContain("شاشات هذه الصفحة", view);
        Assert.DoesNotContain("الخطوة التالية", view);
    }

    [Fact(DisplayName = "أربعة عشر تبويبًا ظاهرًا بترتيب العمل وبلا قائمة منسدلة")]
    public void Fourteen_Visible_Tabs_In_Work_Order()
    {
        var bar = ReadView("Shared", "_MaintTabs.cshtml");
        var order = new[]
        {
            ("اليوم", "/Fleet/Maintenance"),
            ("تذاكر الصيانة", "/Fleet/Maintenance?page=2"),
            ("البلاغات", "/Fleet/Report"),
            ("الضمان", "/Fleet/Warranty"),
            ("المواعيد الدورية", "/Fleet/Maintenance?page=3"),
            ("الوقائية", "/Fleet/Preventive"),
            ("الإطارات", "/Fleet/Tires"),
            ("قائمة الفحص", "/Fleet/Maintenance?page=4"),
            ("الفنيون والأعطال", "/Fleet/Maintenance?page=5"),
            ("الورش", "/Fleet/Economics"),
            ("القطع والشراء", "/Parts/PurchaseRequest"),
            ("التقرير", "/Fleet/MaintenanceReport"),
            ("التوقفات", "/Fleet/Tracking"),
            ("الإعدادات", "/Fleet/Maintenance?page=6")
        };
        var last = -1;
        foreach (var (label, url) in order)
        {
            var i = bar.IndexOf(url, StringComparison.Ordinal);
            Assert.True(i > last, "ترتيب التبويبات مقلوب عند " + label);
            last = i;
            Assert.Contains(label, bar);
        }
        // كلها ظاهرة بلا تمرير أفقي ولا قائمة منسدلة
        Assert.Contains("flex-wrap:wrap", bar);
        Assert.DoesNotContain("overflow-x", bar);
        Assert.DoesNotContain("dropdown", bar);
        Assert.DoesNotContain("المزيد", bar);
    }
}
