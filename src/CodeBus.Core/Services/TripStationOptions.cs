using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// محطات الرحلة كما تعرضها شاشة المكتب بالحرف (أمر المالك ٣١ ديسمبر: «نفس محطات شاشة الحجز في المكتب»).
/// المصدر: قوائم الرحلة نفسها (BoardStationsJson / AlightStationsJson) بترتيب خط السير،
/// ثم فلترة الاتجاه: قائمة الصعود تُستبعد منها محطات الجهة المقابلة، وقائمة النزول تُستبعد منها محطات جهة الرحلة.
/// استُخرجت من TripsController حتى تستعملها الشاشة العامة والمكتب من كود واحد.
/// </summary>
public static class TripStationOptions
{
    /// <summary>محطات الرحلة: (قائمة الصعود، قائمة النزول) بنفس ترتيب شاشة المكتب.</summary>
    public static async Task<(IReadOnlyList<Station> Board, IReadOnlyList<Station> Alight)> DirectionalAsync(
        CodeBusDbContext db, Trip trip, CancellationToken ct = default)
    {
        var cairoToSaid = StationOrdering.IsCairoToSaid(trip.OriginCity, trip.DestinationCity);
        var all = StationOrdering.Load(db, cairoToSaid);

        IReadOnlyList<Station> Allowed(string? json)
        {
            var ids = TripService.StationIdsOf(json);
            return ids.Count == 0 ? all : all.Where(st => ids.Contains(st.Id)).ToList();
        }

        var board = Allowed(trip.BoardStationsJson);
        var alight = Allowed(trip.AlightStationsJson);

        // اتجاه الرحلة: مجموعة مكتب الرحلة، وإلا من اسم مدينة الانطلاق.
        var group = (await db.Offices.AsNoTracking().Where(o => o.Id == trip.OfficeId)
            .Select(o => o.Group).FirstOrDefaultAsync(ct) ?? string.Empty).Trim().ToLowerInvariant();
        if (group.Length == 0)
        {
            static string N(string v) => new string((v ?? string.Empty).Where(ch => !char.IsWhiteSpace(ch)).ToArray()).Replace('أ', 'ا').Replace('ى', 'ي');
            var origin = N(trip.OriginCity);
            var saidNames = StationOrdering.SaidRoute;
            var cairoNames = StationOrdering.CairoRoute.Append("القاهرة").ToArray();
            if (saidNames.Select(N).Any(origin.Contains)) group = "said";
            else if (cairoNames.Select(N).Any(origin.Contains)) group = "cairo";
        }
        if (group is not ("said" or "cairo")) return (board, alight);

        var groups = await GroupsAsync(db, ct);
        var opposite = group == "said" ? "cairo" : "said";
        IReadOnlyList<Station> Filter(IReadOnlyList<Station> list, string excluded)
            => list.Where(st => !(groups.TryGetValue(st.Id, out var g) && g == excluded)).ToList();
        return (Filter(board, opposite), Filter(alight, group));
    }

    /// <summary>مجموعة كل محطة (صعيد/قاهرة) من مجموعة مكتبها — كما في شاشة المكتب.</summary>
    public static async Task<Dictionary<int, string>> GroupsAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        var offices = await db.Offices.AsNoTracking().Select(o => new { o.Id, o.Group }).ToListAsync(ct);
        var byOffice = offices.ToDictionary(o => o.Id, o => (o.Group ?? string.Empty).Trim().ToLowerInvariant());
        var stations = await db.Stations.AsNoTracking().Select(x => new { x.Id, x.OfficeId }).ToListAsync(ct);
        var saidNames = StationOrdering.SaidRoute;
        var cairoNames = StationOrdering.CairoRoute;
        static string Norm(string v) => new string((v ?? string.Empty).Where(ch => !char.IsWhiteSpace(ch) && ch != '-' && ch != '_').ToArray())
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');
        var said = saidNames.Select(Norm).ToHashSet();
        var cairo = cairoNames.Select(Norm).ToHashSet();

        var names = await db.Stations.AsNoTracking().Select(x => new { x.Id, x.Name, x.Governorate }).ToListAsync(ct);
        var governorates = names.ToDictionary(x => x.Id, x => x.Governorate ?? string.Empty);
        var byId = names.ToDictionary(x => x.Id, x => x.Name);

        var result = new Dictionary<int, string>();
        foreach (var st in stations)
        {
            var g = st.OfficeId is not null && byOffice.TryGetValue(st.OfficeId.Value, out var og) ? og : string.Empty;
            if (string.IsNullOrEmpty(g) && byId.TryGetValue(st.Id, out var nm))
            {
                var key = Norm(nm);
                if (said.Contains(key)) g = "said";
                else if (cairo.Contains(key)) g = "cairo";
            }
            if (string.IsNullOrEmpty(g) && byId.TryGetValue(st.Id, out var nm2))
            {
                var gov = governorates.TryGetValue(st.Id, out var gv) ? Norm(gv) : string.Empty;
                if (gov.Contains("قاهر") || gov.Contains("جيز") || gov.Contains("قليوب") || gov.Contains("اسكندر")) g = "cairo";
                else if (gov.Length > 0) g = "said";
            }
            if (!string.IsNullOrEmpty(g)) result[st.Id] = g;
        }
        return result;
    }
}
