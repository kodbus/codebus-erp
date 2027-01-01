using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// ترتيب المحطات الموحَّد في كل الشاشات (أمر المالك ٢٤ ديسمبر: «رتب المحطات»).
/// الترتيب بترتيب **خط السير** لا بالمحافظة ولا بترتيب الإدخال:
/// اتجاه الصعيد ← القاهرة: محطات الصعيد بترتيبها ثم محطات القاهرة بترتيبها.
/// الاتجاه المعاكس (القاهرة ← الصعيد): محطات القاهرة بترتيبها ثم محطات الصعيد **معكوسة**.
/// وأي محطة ليست في الخط تُوضع في آخر القائمة أبجديًا.
/// </summary>
public static class StationOrdering
{
    /// <summary>محطات الصعيد بترتيب خط السير صعودًا إلى القاهرة (أمر المالك).</summary>
    public static readonly string[] SaidRoute =
    {
        "سوهاج", "المراغة", "جهينة", "طهطا", "شطورة", "طما", "البداري", "ساحل سليم", "كردوس", "صدفا", "أبو تيج"
    };

    /// <summary>محطات القاهرة بترتيب خط السير (أمر المالك).</summary>
    /// <summary>
    /// ترتيب محطات القاهرة الرسمي (أمر المالك ٣١ ديسمبر — ينسخ أي ترتيب سابق):
    /// زهراء مدينة نصر · جسر السويس · السلام · المرج · الوايلي · الترعة · الخصوص · مكاوي · رمسيس ·
    /// نادي السكة · الجيزة · المنيب · ١٥ مايو · صقر قريش · المعصرة. أي محطة أخرى آخر القائمة أبجديًا.
    /// </summary>
    public static readonly string[] CairoRoute =
    {
        "زهراء مدينة نصر", "جسر السويس", "السلام", "المرج", "الوايلي", "الترعة", "الخصوص",
        "مكاوي", "رمسيس", "نادي السكة", "الجيزة", "المنيب", "15 مايو", "صقر قريش", "المعصرة"
    };

    /// <summary>توحيد الاسم للمقارنة: بلا مسافات، والألف والتاء المربوطة والياء بأشكالها.</summary>
    public static string Norm(string? v) => new string((v ?? string.Empty).Where(ch => !char.IsWhiteSpace(ch) && ch != '-' && ch != '_').ToArray())
        .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');

    private static readonly HashSet<string> SaidSet = SaidRoute.Select(Norm).ToHashSet();
    private static readonly HashSet<string> CairoSet = CairoRoute.Select(Norm).ToHashSet();

    /// <summary>هل هذه المحطة من محطات الصعيد؟</summary>
    public static bool IsSaid(string? name) => SaidSet.Contains(Norm(name));

    /// <summary>هل هذه المحطة من محطات القاهرة؟</summary>
    public static bool IsCairo(string? name) => CairoSet.Contains(Norm(name));

    /// <summary>
    /// هل الرحلة في اتجاه القاهرة ← الصعيد؟ تُعرف من وجهة الرحلة (أو مصدرها إن كانت الوجهة غير معروفة).
    /// </summary>
    public static bool IsCairoToSaid(string? originCity, string? destinationCity)
    {
        if (IsSaid(destinationCity) && !IsCairo(destinationCity)) return true;
        if (IsCairo(originCity) && !IsSaid(originCity)) return true;
        return false;
    }

    /// <summary>ترتيب خط السير الكامل لاتجاه واحد: قائمة الأسماء بالترتيب.</summary>
    public static IReadOnlyList<string> RouteFor(bool cairoToSaid)
    {
        if (!cairoToSaid) return SaidRoute.Concat(CairoRoute).ToList();
        return CairoRoute.Concat(SaidRoute.Reverse()).ToList();
    }

    /// <summary>يرتّب المحطات بترتيب خط السير، وغير المذكور آخرًا أبجديًا.</summary>
    public static List<Station> Sort(IEnumerable<Station> stations, bool cairoToSaid = false)
    {
        var route = RouteFor(cairoToSaid);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < route.Count; i++)
        {
            var key = Norm(route[i]);
            if (key.Length > 0 && !index.ContainsKey(key)) index[key] = i;
        }

        // المصدر الواحد (أمر المالك ٣١ ديسمبر): عمود الترتيب على المحطة أولًا، ثم ترتيب الخط،
        // ثم غير المذكورة آخرًا أبجديًا. فلا يختلف ترتيب شاشة عن أخرى.
        return stations
            .OrderBy(s => s.Order > 0 ? s.Order : (index.TryGetValue(Norm(s.Name), out var i) ? i + 1 : 9000))
            .ThenBy(s => index.TryGetValue(Norm(s.Name), out var j) ? j : 9000)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>قائمة محطات جاهزة للعرض من قاعدة البيانات مباشرة.</summary>
    public static List<Station> Load(CodeBusDbContext db, bool cairoToSaid = false)
        => Sort(db.Stations.AsNoTracking().ToList(), cairoToSaid);

    /// <summary>
    /// يطبّق الترتيب القياسي على أرقام المحطات في قاعدة البيانات (أمر المالك ٣٠ ديسمبر: «خذ ترتيب نسخة جوجل
    /// وطبّقه عندنا»). الصعيد أولًا بترتيبه ثم القاهرة، فالترتيب يتزايد من الصعيد إلى القاهرة،
    /// وهو ما يُحسب عليه تقاطع أجزاء الخط. المحطات غير المذكورة تبقى بعد المذكورة بترتيبها الحالي.
    /// </summary>
    public static (int Updated, int Unlisted) ApplyCanonicalOrder(CodeBusDbContext db)
    {
        var route = SaidRoute.Concat(CairoRoute).ToList();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < route.Count; i++)
        {
            var key = Norm(route[i]);
            if (key.Length > 0 && !index.ContainsKey(key)) index[key] = i + 1;
        }
        var stations = db.Stations.ToList();
        var updated = 0;
        foreach (var st in stations)
        {
            if (index.TryGetValue(Norm(st.Name), out var ord))
            {
                if (st.Order != ord) { st.Order = ord; updated++; }
            }
        }
        // غير المذكورة: بعد آخر ترتيب، بترتيبها الحالي ثم أبجديًا.
        var tail = route.Count + 1;
        foreach (var st in stations.Where(x => !index.ContainsKey(Norm(x.Name))).OrderBy(x => x.Order).ThenBy(x => x.Name, StringComparer.Ordinal))
        {
            if (st.Order != tail) { st.Order = tail; updated++; }
            tail++;
        }
        db.SaveChanges();
        return (updated, stations.Count(x => !index.ContainsKey(Norm(x.Name))));
    }

    /// <summary>ترتيب المحافظات — بقي للتوافق مع الشاشات التي ما زالت تستدعيه.</summary>
    public static IReadOnlyList<string> GovernorateOrder(CodeBusDbContext db)
    {
        try
        {
            return db.Database.SqlQueryRaw<string>("SELECT Name AS Value FROM GovernorateOrder ORDER BY Ord, Name")
                .ToList()
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
