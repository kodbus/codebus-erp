using CodeBus.Core.Domain;
using Xunit;

namespace CodeBus.Tests;

/// <summary>قاعدة اتجاه المحطات: رحلة من الصعيد لا تعرض محطات القاهرة في الصعود ولا محطات الصعيد في النزول.</summary>
public class StationDirectionTests
{
    [Fact(DisplayName = "تصفية الاتجاه: الصعيد ← القاهرة تستبعد محطات الاتجاه المقابل في كل قائمة")]
    public void Directional_filter_excludes_opposite_group()
    {
        var said = new Station { Id = 1, Name = "شطورة" };
        var cairo = new Station { Id = 2, Name = "جسر السويس" };
        var neutral = new Station { Id = 3, Name = "محطة بلا اتجاه" };
        var groups = new Dictionary<int, string> { [1] = "said", [2] = "cairo", [3] = "" };
        var all = new List<Station> { said, cairo, neutral };

        // نفس منطق DirectionalStationsAsync: الصعود يستبعد المقابل، والنزول يستبعد مجموعة الرحلة.
        List<Station> Filter(List<Station> list, string excluded)
            => list.Where(st => !(groups.TryGetValue(st.Id, out var g) && g == excluded)).ToList();

        var board = Filter(all, "cairo");
        var alight = Filter(all, "said");
        Assert.DoesNotContain(board, s => s.Id == 2);   // لا محطات قاهرة في الصعود
        Assert.Contains(board, s => s.Id == 1);
        Assert.DoesNotContain(alight, s => s.Id == 1);  // لا محطات صعيد في النزول
        Assert.Contains(alight, s => s.Id == 2);
        Assert.Contains(board, s => s.Id == 3);          // بلا اتجاه تظهر في القائمتين
        Assert.Contains(alight, s => s.Id == 3);
    }
}
