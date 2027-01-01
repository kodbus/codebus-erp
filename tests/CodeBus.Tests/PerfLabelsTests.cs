using CodeBus.Web.Infrastructure;
using Xunit;

namespace CodeBus.Tests;

/// <summary>قفل: عمود «الصفحة» في عدّاد الأداء يعرض اسمًا عربيًا، والمسار المجهول يبقى كما هو.</summary>
public class PerfLabelsTests
{
    [Theory(DisplayName = "أسماء الصفحات العربية في عدّاد الأداء")]
    [InlineData("/Users", "المستخدمون")]
    [InlineData("/Account/Login", "الدخول")]
    [InlineData("/Fleet", "الأسطول والصيانة")]
    [InlineData("/Customers", "العملاء والمستحقات")]
    [InlineData("/", "الرئيسية")]
    [InlineData("/Tickets/Search", "الكراسي والتذاكر")]
    [InlineData("/Accounting/Ledger", "قيود اليومية")]
    public void Known_Paths_Have_Arabic_Names(string path, string expected)
        => Assert.Equal(expected, PerfLabels.Name(path));

    [Fact(DisplayName = "مسار مجهول يبقى كما هو بلا اختراع اسم")]
    public void Unknown_Path_Is_Unchanged() => Assert.Equal("/Some/Unknown", PerfLabels.Name("/Some/Unknown"));

    [Fact(DisplayName = "مسار فارغ يعود إلى الرئيسية")]
    public void Empty_Is_Home() => Assert.Equal("/", PerfLabels.Name(null));
}
