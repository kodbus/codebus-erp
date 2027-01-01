using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>أمر المالك ١ يناير: رقم واتساب لا يُفتح إلا بصيغة دولية صحيحة (20 + 10 أرقام).</summary>
public class WhatsAppNumberTests
{
    [Theory(DisplayName = "تطبيع رقم واتساب: كل الصيغ المصرية تنتج 201021779883")]
    [InlineData("01021779883", "201021779883")]
    [InlineData("0102 177 9883", "201021779883")]
    [InlineData("+201021779883", "201021779883")]
    [InlineData("00201021779883", "201021779883")]
    [InlineData("201021779883", "201021779883")]
    [InlineData("1021779883", "201021779883")]
    [InlineData("(010) 2177-9883", "201021779883")]
    public void Normalizes(string raw, string expected)
        => Assert.Equal(expected, WhatsAppNumber.Normalize(raw));

    [Theory(DisplayName = "رقم غير صالح لا يُبنى له رابط")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("12345")]
    [InlineData("447700900123")]
    public void Rejects(string? raw)
    {
        Assert.Null(WhatsAppNumber.Normalize(raw));
        Assert.Null(WhatsAppNumber.Link(raw, "نص"));
    }

    [Fact(DisplayName = "الرابط الناتج يبدأ بـ wa.me/20 ويحمل النص مشفّرًا")]
    public void Builds_Link()
    {
        var href = WhatsAppNumber.Link("01021779883", "أستاذ سامي — كود باص: رابط دفع");
        Assert.NotNull(href);
        Assert.StartsWith("https://wa.me/201021779883?text=", href);
        Assert.DoesNotContain(" ", href);
    }
}
