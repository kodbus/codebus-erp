using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// ترتيب المحطات بترتيب خط السير (أمر المالك ٢٤ ديسمبر: «رتب المحطات») — لا بالمحافظة ولا بترتيب الإدخال،
/// مع عكس ترتيب محطات الصعيد في اتجاه القاهرة ← الصعيد، وغير المذكور آخرًا أبجديًا.
/// </summary>
public class StationRouteOrderTests
{
    private static Station St(int id, string name, string gov = "أخرى") =>
        new() { Id = id, Name = name, Governorate = gov, IsActive = true };

    private static List<Station> All() => new()
    {
        St(1, "الجيزة", "الجيزة"), St(2, "سوهاج", "سوهاج"), St(3, "المراغة", "سوهاج"), St(4, "جهينة", "سوهاج"),
        St(5, "طهطا", "سوهاج"), St(6, "شطورة", "سوهاج"), St(7, "طما", "سوهاج"), St(8, "كردوس", "أسيوط"),
        St(9, "صدفا", "أسيوط"), St(10, "أبو تيج", "أسيوط"), St(11, "البداري", "أسيوط"), St(12, "ساحل سليم", "أسيوط"),
        St(13, "زهراء مدينة نصر", "القاهرة"), St(14, "المرج", "القاهرة"), St(15, "السلام", "القاهرة"),
        St(16, "الوايلي", "القاهرة"), St(17, "الترعة", "القاهرة"), St(18, "رمسيس", "القاهرة"),
        St(19, "نادي السكة", "القاهرة"), St(20, "منشية ناصر", "القاهرة"), St(21, "جسر السويس", "القاهرة"),
        St(22, "صقر قريش", "القاهرة"), St(23, "المعصرة", "القاهرة"), St(24, "المنيب", "القاهرة"),
        St(25, "15 مايو", "القاهرة"), St(26, "الخصوص", "القاهرة"), St(27, "مكاوي", "أخرى")
    };

    [Fact(DisplayName = "اتجاه الصعيد ← القاهرة: الصعيد بترتيب الخط ثم القاهرة، وغير المذكور آخرًا أبجديًا")]
    public void Said_to_cairo_follows_the_route()
    {
        var sorted = StationOrdering.Sort(All());
        var names = sorted.Select(s => s.Name).ToList();
        var expectedStart = new[] { "سوهاج", "المراغة", "جهينة", "طهطا", "شطورة", "طما", "كردوس", "صدفا", "أبو تيج", "البداري", "ساحل سليم" };
        Assert.Equal(expectedStart, names.Take(11).ToArray());
        Assert.Equal("زهراء مدينة نصر", names[11]);
        Assert.Equal("الخصوص", names[25]);
        Assert.Equal("مكاوي", names.Last()); // ليست في الخط → آخر القائمة
    }

    [Fact(DisplayName = "اتجاه القاهرة ← الصعيد: القاهرة أولًا ثم محطات الصعيد معكوسة")]
    public void Cairo_to_said_reverses_the_said_route()
    {
        var sorted = StationOrdering.Sort(All(), cairoToSaid: true);
        var names = sorted.Select(s => s.Name).ToList();
        Assert.Equal("زهراء مدينة نصر", names[0]);
        Assert.Equal("الخصوص", names[14]);
        var expectedSaid = new[] { "ساحل سليم", "البداري", "أبو تيج", "صدفا", "كردوس", "طما", "شطورة", "طهطا", "جهينة", "المراغة", "سوهاج" };
        Assert.Equal(expectedSaid, names.Skip(15).Take(11).ToArray());
        Assert.Equal("مكاوي", names.Last());
    }

    [Fact(DisplayName = "الاتجاه يُعرف من وجهة الرحلة أو مصدرها")]
    public void Direction_is_detected_from_the_trip()
    {
        Assert.False(StationOrdering.IsCairoToSaid("سوهاج", "رمسيس"));
        Assert.True(StationOrdering.IsCairoToSaid("رمسيس", "سوهاج"));
        Assert.True(StationOrdering.IsCairoToSaid("القاهرة", "طهطا"));
        Assert.False(StationOrdering.IsCairoToSaid("سوهاج", "أسيوط"));
    }

    [Fact(DisplayName = "توحيد الأسماء: أبوتيج = أبو تيج، وبلا مسافات")]
    public void Names_are_normalised()
    {
        Assert.Equal(StationOrdering.Norm("أبو تيج"), StationOrdering.Norm("ابوتيج"));
        Assert.True(StationOrdering.IsSaid("ابوتيج"));
        Assert.True(StationOrdering.IsCairo("زهراءمدينةنصر"));
        Assert.True(StationOrdering.IsCairo("جسر السويس"));
    }
}

/// <summary>قوائم المحطات في شاشات السيرفر تُبنى من StationsAsync — يجب أن تخرج بترتيب خط السير لا أبجديًا.</summary>
public class StationListOrderTests
{
    [Fact(DisplayName = "قائمة محطات الشاشات (StationsAsync) بترتيب خط السير لا بالحروف")]
    public async Task StationsAsync_follows_route_order()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        db.Stations.AddRange(
            new Station { Name = "الجيزة", Order = 1, IsActive = true },
            new Station { Name = "المرج", Order = 2, IsActive = true },
            new Station { Name = "سوهاج", Order = 3, IsActive = true },
            new Station { Name = "طهطا", Order = 4, IsActive = true },
            new Station { Name = "مكاوي", Order = 5, IsActive = true });
        await db.SaveChangesAsync();

        var service = new CustomerService(db, fx.Clock, new AuditService(db, fx.Clock));
        var list = (await service.StationsAsync()).Select(s => s.Name).ToList();

        // الصعيد بترتيب الخط أولًا (سوهاج ثم طهطا)، ثم القاهرة بترتيب خطها (المرج قبل الجيزة) — لا أبجديًا
        Assert.Equal(new[] { "سوهاج", "طهطا", "المرج", "الجيزة", "مكاوي" }, list.ToArray());
    }
}
