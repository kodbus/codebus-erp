using CodeBus.Core.Security;
using Xunit;

namespace CodeBus.Tests;

/// <summary>بند الحماية ٥: إلزام كلمة مرور قوية.</summary>
public class PasswordPolicyTests
{
    [Theory(DisplayName = "كلمات ضعيفة تُرفض")]
    [InlineData("")]
    [InlineData("short1")]                 // قصيرة
    [InlineData("alllettersonly")]         // بلا رقم
    [InlineData("1234567890")]             // بلا حرف
    [InlineData("Pass 123456")]            // مسافة
    [InlineData("aaaaaaaaaaaa1")]          // حروف مكرّرة
    [InlineData("MyCodeBus2026x")]         // تحتوي كلمة شائعة
    public void Rejects(string pwd) => Assert.False(PasswordPolicy.Validate(pwd).Ok, pwd);

    [Theory(DisplayName = "كلمات قوية تُقبل")]
    [InlineData("Nile2026Bus!")]
    [InlineData("Sohag#Travel7")]
    [InlineData("Code2026Night")]
    public void Accepts(string pwd) => Assert.True(PasswordPolicy.Validate(pwd).Ok, pwd);

    [Fact(DisplayName = "الرسالة عربية وتشرح السبب")]
    public void Error_Is_Arabic()
    {
        var r = PasswordPolicy.Validate("123");
        Assert.False(r.Ok);
        Assert.Contains("أحرف", r.Error!);
    }
}
