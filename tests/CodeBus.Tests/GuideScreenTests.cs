using CodeBus.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CodeBus.Tests;

/// <summary>«دليل البرنامج»: شاشة واحدة للموظف الجديد — لازم تفتح دائمًا بلا بيانات ولا صلاحيات خاصة.</summary>
public class GuideScreenTests
{
    [Fact(DisplayName = "دليل البرنامج: الصفحة تُفتح وتُرجع العرض بلا أي اعتماد على قاعدة البيانات")]
    public void Guide_opens_without_data()
    {
        var controller = new GuideController();
        var result = controller.Index();
        Assert.IsType<ViewResult>(result);
    }

    [Fact(DisplayName = "دليل البرنامج: الصفحة موجودة في المشروع ولها رابط في القائمة")]
    public void Guide_view_and_nav_link_exist()
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var view = System.IO.Path.Combine(root, "src", "CodeBus.Web", "Views", "Guide", "Index.cshtml");
        var layout = System.IO.Path.Combine(root, "src", "CodeBus.Web", "Views", "Shared", "_Layout.cshtml");
        Assert.True(System.IO.File.Exists(view), "ملف شاشة دليل البرنامج غير موجود: " + view);
        // بعد تنظيم القائمة إلى أقسام (٢٧ ديسمبر) صار الرابط تبويبًا داخل قسم «الإدارة والإعدادات».
        var tabs = System.IO.Path.Combine(root, "src", "CodeBus.Web", "Infrastructure", "SectionTabs.cs");
        var reachable = System.IO.File.ReadAllText(layout).Contains("دليل البرنامج")
                        || System.IO.File.ReadAllText(tabs).Contains("دليل البرنامج");
        Assert.True(reachable, "دليل البرنامج ليس له رابط في القائمة ولا تبويب في أي قسم");
    }
}
