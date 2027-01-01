using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل أداة دفع جلسة بتروآب (أمر المالك ٢٨ ديسمبر): زر مفضلة يرسل الرمز إلى /Petroapp/PushSession
/// برأس X-Api-Key، والحماية: HTTPS فقط، سياسة CORS ضيقة للبوابة وحدها، حدّ محاولات، ولا كتابة للرمز في أي صفحة أو سجل.
/// </summary>
public class PetroPushToolTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var path = Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "ملف غير موجود: " + path);
        return File.ReadAllText(path);
    }

    [Fact(DisplayName = "زر المفضلة: يقرأ الرمز من الصفحة، يرسله بـX-Api-Key، ويقول النتيجة بالعربية")]
    public void Bookmarklet_Sends_Token_With_Api_Key_And_Arabic_Result()
    {
        var js = CodeBus.Web.Controllers.PetroappController.BuildPushBookmarklet("KEY-TEST-123");
        Assert.StartsWith("javascript:", js);
        Assert.Contains("https://codebus.doasp.net/Petroapp/PushSession", js);
        Assert.Contains("X-Api-Key", js);
        Assert.Contains("KEY-TEST-123", js);
        Assert.Contains("localStorage", js);
        Assert.Contains("sessionStorage", js);
        Assert.Contains("تم دفع الجلسة", js);
        Assert.Contains("لم أجد رمز الجلسة", js);
        // لا يكتب الرمز ولا يخزّنه: لا setItem ولا سجل
        Assert.DoesNotContain("setItem", js);
        Assert.DoesNotContain("console.log", js);
    }

    [Fact(DisplayName = "الحماية: HTTPS فقط، CORS للبوابة وحدها، حدّ محاولات، وتخزين مشفّر")]
    public void Push_Endpoint_Is_Hardened()
    {
        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "PetroappController.cs");
        Assert.Contains("EnableCors(\"petroapp-push\")", ctrl);
        Assert.Contains("الاتصال يجب أن يكون HTTPS", ctrl);
        Assert.Contains("_limiter.Allow", ctrl);
        Assert.Contains("SaveSessionAsync", ctrl);   // التخزين عبر PetroAppCredentials (مشفّر بـDataProtection)
        // لا يُكتب الرمز في أي سجل: سطر التدقيق يذكر وجوده فقط لا قيمته
        Assert.Contains("token={after.HasToken}", ctrl);
        Assert.DoesNotContain("token=\" + token", ctrl);

        var program = RepoFile("src", "CodeBus.Web", "Program.cs");
        Assert.Contains("AddCors", program);
        Assert.Contains("https://app.petroappeg.com", program);
        Assert.Contains("X-Api-Key", program);
        Assert.Contains("app.UseCors(\"petroapp-push\")", program);

        var creds = RepoFile("src", "CodeBus.Web", "Infrastructure", "PetroAppCredentials.cs");
        Assert.Contains("_protector.Protect", creds);
        Assert.Contains("TokenKey", creds);
    }

    [Fact(DisplayName = "تفعيل مسار الجلسة للمالك وحده، وطريق ملف JSON يبقى عاملًا")]
    public void Session_Path_Toggle_Is_Owner_Only_And_Keeps_Json_Path()
    {
        var ctrl = RepoFile("src", "CodeBus.Web", "Controllers", "PetroappController.cs");
        Assert.Contains("public async Task<IActionResult> SessionPath", ctrl);
        Assert.Contains("petroapp.sessionEnabled", ctrl);
        Assert.Contains("if (actor.Role != Role.Owner) return Forbid();", ctrl);
        // مسار الملف لم يُمسّ: زر الاستيراد وواجهته باقية
        var view = RepoFile("src", "CodeBus.Web", "Views", "Petroapp", "Index.cshtml");
        Assert.Contains("ImportFile", view);
        Assert.Contains("اختر ملف التعبئات", view);
        // أداة الدفع صارت جزئية مستقلة تُضمَّن في شاشة الربط (كانت داخل Link.cshtml).
        var linkView = RepoFile("src", "CodeBus.Web", "Views", "Petroapp", "Link.cshtml");
        var pushTool = RepoFile("src", "CodeBus.Web", "Views", "Petroapp", "_PushTool.cshtml");
        Assert.Contains("_PushTool", linkView);
        Assert.Contains("دفع جلسة بتروآب من المتصفح", pushTool);
        Assert.Contains("PushBookmarklet", pushTool);
        Assert.Contains("طريق ملف التعبئات", pushTool);   // النص انتقل إلى الجزئية مع أداة الدفع
    }
}
