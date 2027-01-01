using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// ترتيب المحطات صار بترتيب خط السير (أمر المالك ٢٤ ديسمبر: «رتب المحطات») لا بالمحافظة،
/// وهذه الاختبارات تحرس القاعدة الجديدة: المحطة داخل الخط بموضعها في الخط، وخارجه آخرًا أبجديًا.
/// </summary>
public class StationOrderTests
{
    private static Station S(int id, string name, string? gov, int order) =>
        new() { Id = id, Name = name, Governorate = gov!, Order = order, IsActive = true };

    [Fact(DisplayName = "المحطات: الترتيب بخط السير لا بالمحافظة ولا بترتيب الإدخال")]
    public void Sort_Follows_Route_Not_Governorate()
    {
        var list = new[]
        {
            S(1, "الجيزة", "الجيزة", 0),
            S(2, "كردوس", "أسيوط", 2),
            S(3, "سوهاج", "سوهاج", 0),
            S(4, "البداري", "أسيوط", 1),
            S(5, "رمسيس", "القاهرة", 5),
            S(6, "أبو تيج", "أسيوط", 0),
        };

        var sorted = StationOrdering.Sort(list);
        Assert.Equal(new[] { "سوهاج", "كردوس", "أبو تيج", "البداري", "رمسيس", "الجيزة" },
            sorted.Select(s => s.Name).ToArray());
    }

    [Fact(DisplayName = "المحطات: محطة خارج الخط تُوضع في النهاية، والاسم يفصل عند التساوي")]
    public void Sort_Unknown_Station_Last_And_Stable_By_Name()
    {
        var list = new[]
        {
            S(1, "ب محطة", "غير معروفة", 0),
            S(2, "أ محطة", "غير معروفة", 0),
            S(3, "طهطا", "سوهاج", 0),
            S(4, "المراغة", "سوهاج", 0),
        };

        var sorted = StationOrdering.Sort(list);
        Assert.Equal(new[] { "المراغة", "طهطا", "أ محطة", "ب محطة" }, sorted.Select(s => s.Name).ToArray());
    }

    [Fact(DisplayName = "المحطات: القائمة الفارغة لا ترمي")]
    public void Sort_Handles_Empty_Inputs()
    {
        Assert.Empty(StationOrdering.Sort(Array.Empty<Station>()));
        var one = StationOrdering.Sort(new[] { S(1, "سوهاج", null!, 0) });
        Assert.Single(one);
    }
}
