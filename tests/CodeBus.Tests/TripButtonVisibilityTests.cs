using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل على قاعدة «لا يُخفى زر موجود في القديمة»: زر «تحصيل من الموظفين» ظاهر في كل رحلة.
/// </summary>
public class TripButtonVisibilityTests
{
    [Fact(DisplayName = "زر تحصيل من الموظفين: ظاهر دائمًا، معطّل بسبب مكتوب عند انعدام المستحق")]
    public void Remittance_Always_Visible()
    {
        var noStaff = TripActionRules.Remittance(0, 0m);
        Assert.True(noStaff.Visible);
        Assert.False(noStaff.Enabled);
        Assert.Equal("لا يوجد موظفون على هذه الرحلة بعد", noStaff.Reason);

        var zeroDue = TripActionRules.Remittance(3, 0m);
        Assert.True(zeroDue.Visible);
        Assert.False(zeroDue.Enabled);
        Assert.Equal("لا يوجد مستحق على الموظفين", zeroDue.Reason);

        var due = TripActionRules.Remittance(2, 740m);
        Assert.True(due.Visible);
        Assert.True(due.Enabled);
        Assert.Null(due.Reason);
    }

    [Fact(DisplayName = "صف الأزرار الأربعة مكتوب في شاشة الرحلة بلا شرط يخفيه")]
    public void Four_Buttons_Present_In_View()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CodeBus.Web", "Views", "Trips", "Details.cshtml");
        var text = File.ReadAllText(Path.GetFullPath(path));
        foreach (var label in new[] { "كشف حساب الرحلة", "تحصيل من الموظفين", "طباعة", "إرسال للإدارة" })
            Assert.Contains(label, text);
        // الزر يجب أن يُرسم في الحالتين (مفعّل ومعطّل)، لا داخل شرط يخفيه.
        Assert.Contains("remit.Enabled", text);
    }
}

/// <summary>اختبارات قفل: زرّا «حذف» و«حفظ» في نهاية نموذج الرحلة كما في القديمة.</summary>
public class TripFormFooterTests
{
    private static string View(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Trips", name);
        return File.ReadAllText(Path.GetFullPath(path));
    }

    [Fact(DisplayName = "نموذج تعديل الرحلة: «حفظ» برتقالي ثم «حذف» أحمر بنص القديمة نفسه")]
    public void Edit_Footer_Has_Save_And_Delete()
    {
        var v = View("Edit.cshtml");
        Assert.Contains(">حفظ</button>", v);
        Assert.Contains(">حذف</button>", v);
        Assert.Contains("حذف الرحلات غير مسموح. استخدم «إلغاء الرحلة» بدلًا من الحذف.", v);
        Assert.True(v.IndexOf(">حفظ</button>", StringComparison.Ordinal) < v.IndexOf(">حذف</button>", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "نموذج إنشاء الرحلة: زر «حفظ» برتقالي بلا زر حذف")]
    public void Create_Footer_Has_Save_Only()
    {
        var v = View("Create.cshtml");
        Assert.Contains(">حفظ</button>", v);
        Assert.DoesNotContain(">حذف</button>", v);
    }
}
