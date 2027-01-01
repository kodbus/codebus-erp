using CodeBus.Web.Infrastructure;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر main ٢٧ ديسمبر: لا تظهر رسالة تحقق إنجليزية بجانب العربية في أي شاشة.
/// هذا القفل يمنع رجوع «The LineName field is required.» وأمثالها.
/// </summary>
public class ArabicValidationTests
{
    [Theory(DisplayName = "الرسائل الإنجليزية الافتراضية تُترجم إلى عربية")]
    [InlineData("The LineName field is required.", "هذا الحقل مطلوب.")]
    [InlineData("The value 'abc' is not valid for SeatCapacity.", "القيمة غير صحيحة.")]
    [InlineData("The field TicketPrice must be a number.", "يجب أن يكون رقمًا.")]
    [InlineData("The field Notes must be a string with a maximum length of 300.", "النص أطول من المسموح.")]
    [InlineData("Some unexpected english text", "تحقق من هذه البيانات.")]
    public void English_messages_are_translated(string input, string expected)
        => Assert.Equal(expected, ArabicValidationFilter.Translate(input));

    [Theory(DisplayName = "الرسائل العربية تبقى كما هي، والفراغ لا يُلمس")]
    [InlineData("اسم خط السير مطلوب.")]
    [InlineData("الحافلة غير موجودة.")]
    [InlineData("المبلغ يجب أن يكون أكبر من صفر.")]
    public void Arabic_messages_are_untouched(string input)
        => Assert.Null(ArabicValidationFilter.Translate(input));

    [Fact(DisplayName = "النص الفارغ لا يُترجم")]
    public void Empty_is_ignored()
    {
        Assert.Null(ArabicValidationFilter.Translate(null));
        Assert.Null(ArabicValidationFilter.Translate("   "));
    }
}
