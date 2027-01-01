using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>اختبارات قفل: ترتيب «المكاتب المشتركة» كما في القديمة (STORDER).</summary>
public class SharedOfficeOrderTests
{
    private static Office O(int id, string name, string? group) => new() { Id = id, Name = name, Group = group, Code = "C" + id };

    [Fact]
    public void Groups_Follow_Said_Then_Cairo_Then_Rest()
    {
        var offices = new[]
        {
            O(1, "مكتب المنيا", null),
            O(2, "مكتب طهطا", "said"),
            O(3, "مكتب المرج", "cairo"),
            O(4, "مكتب سوهاج", "said"),
            O(5, "مكتب جهينة", "said")
        };
        var groups = SharedOfficeOrder.Grouped(offices, null);
        Assert.Equal(3, groups.Count);
        Assert.Equal("مكاتب الصعيد", groups[0].Title);
        Assert.Equal(new[] { "مكتب سوهاج", "مكتب المراغة".Replace("المراغة", "جهينة"), "مكتب طهطا" }, groups[0].Offices.Select(x => x.Name));
        Assert.Equal("مكاتب القاهرة", groups[1].Title);
        Assert.Equal("مكتب المرج", groups[1].Offices[0].Name);
        Assert.Equal("مكاتب بلا مجموعة", groups[2].Title);
    }

    [Fact]
    public void Trip_Office_Is_Excluded()
    {
        var offices = new[] { O(1, "مكتب سوهاج", "said"), O(2, "مكتب طهطا", "said") };
        var groups = SharedOfficeOrder.Grouped(offices, 1);
        Assert.Single(groups);
        Assert.Equal("مكتب طهطا", groups[0].Offices[0].Name);
    }

    [Fact]
    public void Norm_Strips_Office_Prefix_And_Hamza()
    {
        Assert.Equal(SharedOfficeOrder.Norm("سوهاج"), SharedOfficeOrder.Norm("مكتب سوهاج"));
        Assert.Equal(SharedOfficeOrder.Norm("ابوتيج"), SharedOfficeOrder.Norm("أبوتيج"));
        // القديمة لا توحّد ة/ه، فالاسمان مختلفان عندها أيضًا — نحافظ على نفس السلوك.
        Assert.NotEqual(SharedOfficeOrder.Norm("شطورة"), SharedOfficeOrder.Norm("شطوره"));
    }
}
