using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// ترتيب المكاتب الموحَّد في كل شاشات البرنامج (أمر المالك ٣١ ديسمبر: «كما هي لم ترتب في المكاتب والفروع، ورتبها في الخزن»).
/// المصدر الواحد هو StationOrdering: مكاتب الصعيد أولًا بترتيب المحطات الرسمي، ثم مكاتب القاهرة بترتيبه،
/// ثم أي مكتب غير مرتبط بمحطة في الآخر. المكتب الرئيسي يبقى أول القائمة كما هو الآن (لا تغييره بلا سبب).
/// </summary>
public static class OfficeOrdering
{
    /// <summary>اسم المحطة من اسم المكتب: «مكتب سوهاج» ← «سوهاج».</summary>
    public static string StationName(string? officeName)
    {
        var s = (officeName ?? string.Empty).Trim();
        if (s.StartsWith("مكتب", StringComparison.Ordinal)) s = s.Substring(4).Trim();
        return s;
    }

    /// <summary>رتبة المكتب: 0 الرئيسي، 101+ الصعيد، 201+ القاهرة، 190/290 محطة غير مذكورة داخل مجموعتها، 900 بلا محطة.</summary>
    public static int Rank(Office office)
    {
        var name = (office.Name ?? string.Empty).Trim();
        if (office.Group is null && name.StartsWith("المكتب الرئيسي", StringComparison.Ordinal)) return 0;
        var station = StationOrdering.Norm(StationName(name));
        var group = (office.Group ?? string.Empty).Trim().ToLowerInvariant();
        if (group == "said") return 100 + IndexOf(StationOrdering.SaidRoute, station, 90);
        if (group == "cairo") return 200 + IndexOf(StationOrdering.CairoRoute, station, 90);
        return 900;
    }

    private static int IndexOf(IReadOnlyList<string> route, string station, int unknown)
    {
        for (var i = 0; i < route.Count; i++)
            if (StationOrdering.Norm(route[i]) == station) return i + 1;
        return unknown;
    }

    /// <summary>يرتّب قائمة مكاتب بترتيب واحد لكل الشاشات: مجموعة ثم محطة ثم الاسم.</summary>
    public static List<Office> Sort(IEnumerable<Office> offices)
        => offices.OrderBy(Rank).ThenBy(o => o.Name, StringComparer.Ordinal).ToList();

    /// <summary>يرتّب الخزائن بترتيب مكاتبها (مجموعة ثم محطة)، ثم باسم الخزنة — لا برقم المكتب.</summary>
    public static List<CashBox> SortBoxes(IEnumerable<CashBox> boxes, IEnumerable<Office> offices)
    {
        var ranks = new Dictionary<int, int>();
        foreach (var o in offices) ranks[o.Id] = Rank(o);
        return boxes
            .OrderBy(b => ranks.TryGetValue(b.OfficeId, out var r) ? r : 9000)
            .ThenBy(b => b.Name, StringComparer.Ordinal)
            .ToList();
    }
}
