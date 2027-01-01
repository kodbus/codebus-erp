using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل قراءة أنواع الصيانة (عيب ٢٨ ديسمبر): قيمة k الفارغة (null) في JSON كانت تُسقط القراءة كلها
/// وترجع القائمة الافتراضية بلا مدة كيلومترات. الآن تُقرأ الأنواع كلها وتُترك كيلومترات الفارغ بلا قيمة.
/// </summary>
public class MaintTypesJsonTests
{
    [Fact(DisplayName = "k رقمية و k فارغة في نفس النص: تُقرأ كل الأنواع، والفارغة بلا مدة كيلومترات")]
    public void Mixed_Km_Values_Are_Parsed()
    {
        const string json = "[{\"n\":\"تغيير زيت\",\"d\":90,\"k\":10000},{\"n\":\"فحص فرامل\",\"d\":30,\"k\":null},{\"n\":\"فحص إطارات\",\"d\":180}]";
        var rows = MaintTypesJson.Parse(json);
        Assert.Equal(3, rows.Count);
        Assert.Equal(10000, rows[0].Km);
        Assert.Null(rows[1].Km);
        Assert.Null(rows[2].Km);
        Assert.Equal(180, rows[2].Days);
    }

    [Fact(DisplayName = "نص فارغ أو تالف لا يرمي استثناءً")]
    public void Empty_Or_Broken_Json_Returns_Empty()
    {
        Assert.Empty(MaintTypesJson.Parse(null));
        Assert.Empty(MaintTypesJson.Parse(""));
        Assert.Empty(MaintTypesJson.Parse("not json"));
        Assert.Empty(MaintTypesJson.Parse("{\"n\":\"x\"}"));
    }

    [Fact(DisplayName = "المدة الصفرية أو السالبة تصير ٣٠ يومًا، والكيلومترات الصفرية تُترك فارغة")]
    public void Invalid_Days_And_Zero_Km_Are_Normalized()
    {
        var rows = MaintTypesJson.Parse("[{\"n\":\"بند\",\"d\":0,\"k\":0}]");
        var r = Assert.Single(rows);
        Assert.Equal(30, r.Days);
        Assert.Null(r.Km);
    }
}
