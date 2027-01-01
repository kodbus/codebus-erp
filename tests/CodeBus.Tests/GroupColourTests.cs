using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: ألوان «المجموعة» بنفس قيم القديمة (grpTag في app.html سطر 422).</summary>
public class GroupColourTests
{
    private static string Read(params string[] parts)
    {
        var path = Path.Combine(new[] { AppContext.BaseDirectory, "..", "..", "..", "..", ".." }.Concat(parts).ToArray());
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "ألوان المجموعة: الصعيد أخضر #ecfdf5/#166534 والقاهرة أزرق #eff6ff/#1e40af بخط عريض")]
    public void Group_Colours_Match_Old_App()
    {
        var css = Read("src", "CodeBus.Web", "wwwroot", "css", "site.css");
        Assert.Contains(".badge-said{background:#ecfdf5;color:#166534;font-weight:700}", css);
        Assert.Contains(".badge-cairo{background:#eff6ff;color:#1e40af;font-weight:700}", css);
    }

    [Fact(DisplayName = "جدول رحلات اليوم: خلية المجموعة تُلوَّن بنفس الأصناف")]
    public void Home_Today_Table_Uses_Group_Badges()
    {
        var view = Read("src", "CodeBus.Web", "Views", "Home", "Index.cshtml");
        Assert.Contains("badge badge-said", view);
        Assert.Contains("badge badge-cairo", view);
    }
}
