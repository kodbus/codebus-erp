using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل أمر المالك ٢٩ ديسمبر (300781604): «احذف شاشة اليوم من البرنامج وارجع الشاشة الرئيسية كما كانت في السابق».
/// يمنع رجوع «اليوم» إلى القائمة أو تحويل الرئيسية والدخول إليها، ويؤكد أن الصفحة لم تُمحَ من الكود.
/// </summary>
public class NoTodayScreenTests
{
    private static string Path2(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        foreach (var p in parts) path = Path.Combine(path, p);
        return Path.GetFullPath(path);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path2(parts));

    [Fact(DisplayName = "القائمة الجانبية: لا بند «اليوم» إطلاقًا")]
    public void Sidebar_Has_No_Today_Item()
    {
        var layout = Read("Views", "Shared", "_Layout.cshtml");
        Assert.DoesNotContain("asp-controller=\"Today\"", layout);
    }

    [Fact(DisplayName = "الرئيسية لا تُحوِّل إلى «اليوم» وتعرض لوحة التحكم")]
    public void Home_Does_Not_Redirect_To_Today()
    {
        var ctl = Read("Controllers", "HomeController.cs");
        Assert.DoesNotContain("RedirectToAction(\"Index\", \"Today\")", ctl);
        var view = Read("Views", "Home", "Index.cshtml");
        Assert.Contains("لوحة التحكم", view);
    }

    [Fact(DisplayName = "بعد الدخول تُفتح الرئيسية لا «اليوم»")]
    public void Login_Lands_On_Home()
    {
        var ctl = Read("Controllers", "AccountController.cs");
        Assert.DoesNotContain("\"Today\"", ctl);
        Assert.Contains("RedirectToAction(\"Index\", \"Home\")", ctl);
    }

    [Fact(DisplayName = "صفحة «اليوم» باقية في الكود ومخفية — لا تُحذف ولا ينكسر رابطها")]
    public void Today_Still_Exists_But_Hidden()
    {
        Assert.True(File.Exists(Path2("Controllers", "TodayController.cs")));
        Assert.True(File.Exists(Path2("Views", "Today", "Index.cshtml")));
        Assert.Contains("class TodayController", Read("Controllers", "TodayController.cs"));
    }
}
