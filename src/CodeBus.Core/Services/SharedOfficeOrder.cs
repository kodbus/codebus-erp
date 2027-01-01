using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// ترتيب «المكاتب المشتركة» كما في النسخة القديمة (app.html سطر 392 STORDER):
/// مكاتب الصعيد أولًا ثم مكاتب القاهرة ثم ما بلا مجموعة، وداخل كل مجموعة ترتيب المحطات نفسه.
/// أمر المالك ٣١ ديسمبر: المصدر الواحد للترتيب هو StationOrdering — لا قائمة ثانية هنا.
/// </summary>
public static class SharedOfficeOrder
{
    public static IReadOnlyList<string> Said => StationOrdering.SaidRoute;

    public static IReadOnlyList<string> Cairo => StationOrdering.CairoRoute;

    /// <summary>تنظيف الاسم كما في القديمة: حذف «مكتب» من البداية وتوحيد الألف والياء والمسافات.</summary>
    public static string Norm(string? name) => StationOrdering.Norm(OfficeOrdering.StationName(name));

    /// <summary>يُرجع المكاتب مقسّمة بعناوينها بالترتيب الرسمي، مع استثناء مكتب الرحلة نفسه.</summary>
    public static IReadOnlyList<(string Title, IReadOnlyList<Office> Offices)> Grouped(
        IEnumerable<Office> offices, int? excludeOfficeId)
    {
        var list = offices.Where(o => o.Id != (excludeOfficeId ?? 0)).ToList();
        var result = new List<(string, IReadOnlyList<Office>)>();
        var seen = new HashSet<int>();

        void Add(string title, string group)
        {
            var groupOffices = OfficeOrdering.Sort(list
                .Where(o => string.Equals(o.Group ?? string.Empty, group, StringComparison.OrdinalIgnoreCase))
                .Where(o => !seen.Contains(o.Id)));
            if (groupOffices.Count == 0) return;
            foreach (var o in groupOffices) seen.Add(o.Id);
            result.Add((title, groupOffices));
        }

        Add("مكاتب الصعيد", "said");
        Add("مكاتب القاهرة", "cairo");

        var rest = OfficeOrdering.Sort(list.Where(o => !seen.Contains(o.Id)));
        if (rest.Count > 0) result.Add(("مكاتب بلا مجموعة", rest));
        return result;
    }
}
