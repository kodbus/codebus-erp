using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل عطب ٢٨ ديسمبر (حيّ): شاشة `/Permissions` كانت تعرض مربّعات المنح والسحب فارغة مهما كان المحفوظ،
/// فأي حفظ من الشاشة يمحو المنح الفردي القائم (وقع فعلًا مع حسابَي كريم ويحيي وأُعيد في دقيقتين).
/// القاعدة: المربّعات تُعلَّم بالمحفوظ قبل أي حفظ، والمكاتب كذلك.
/// </summary>
public class PermissionScreenKeepsOverridesTests
{
    private static string Source(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src");
        foreach (var p in parts) path = Path.Combine(path, p);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "شاشة الصلاحيات: المربّعات معلَّمة بالمحفوظ (منح/سحب/مكاتب) قبل الحفظ")]
    public void Screen_Prechecks_Stored_Overrides()
    {
        var controller = Source("CodeBus.Web", "Controllers", "PermissionsController.cs");
        Assert.Contains("OverridesById", controller);
        Assert.Contains("ScopeById", controller);

        var view = Source("CodeBus.Web", "Views", "Permissions", "Index.cshtml");
        Assert.Contains("HasGrant(", view);
        Assert.Contains("HasDeny(", view);
        Assert.Contains("checked=\"@HasGrant", view);
        Assert.Contains("checked=\"@HasDeny", view);
        Assert.Contains("checked=\"@scopeHas", view);
        // ولا يُقرأ قاموس مجهول النوع (السبب الأصلي: التحويل يفشل فيبقى كل شيء فارغًا)
        Assert.DoesNotContain("as Dictionary<int, dynamic> ?? new();\n    var users", view.Replace("\r", ""));
    }
}
