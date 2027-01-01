using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// استهلاك الوقود لتر لكل ١٠٠ كم (فكرة المالك): يُحسب من عدّاد الكيلومترات في تعبئات الحافلة.
/// المسافة = آخر عدّاد − أول عدّاد، واللترات = كل التعبئات بعد الأولى (الأولى تملأ الخزان).
/// تنبيه التجاوز: آخر تعبئة تزيد على المعدل العام بنسبة ٢٠٪ أو أكثر.
/// </summary>
public static class FuelEfficiency
{
    public const decimal AlertRatio = 1.2m;

    public sealed record Row(string Bus, decimal Litres, int Km, decimal Per100, decimal? LastPer100, bool Alert);

    /// <summary>يحسب صفًا لكل حافلة عندها تعبّئتان على الأقل بعدّاد كيلومترات صحيح.</summary>
    public static IReadOnlyList<Row> Compute(IEnumerable<FuelLog> logs, Func<int, string> busName)
    {
        var rows = new List<Row>();
        foreach (var g in logs.Where(f => f.OdometerKm.HasValue && f.OdometerKm.Value > 0).GroupBy(f => f.BusId))
        {
            var list = g.OrderBy(f => f.Date).ThenBy(f => f.Id).ToList();
            if (list.Count < 2) continue;
            var km = list[^1].OdometerKm!.Value - list[0].OdometerKm!.Value;
            if (km <= 0) continue;
            var litres = list.Skip(1).Sum(f => f.Litres);
            if (litres <= 0) continue;
            var per100 = litres / km * 100m;
            decimal? lastPer100 = null;
            var seg = list[^1].OdometerKm!.Value - list[^2].OdometerKm!.Value;
            if (seg > 0 && list[^1].Litres > 0) lastPer100 = list[^1].Litres / seg * 100m;
            var alert = lastPer100.HasValue && lastPer100.Value > per100 * AlertRatio;
            rows.Add(new Row(busName(g.Key), decimal.Round(litres, 1), km, decimal.Round(per100, 1),
                lastPer100 is null ? null : decimal.Round(lastPer100.Value, 1), alert));
        }
        return rows.OrderByDescending(r => r.Per100).ToList();
    }
}
