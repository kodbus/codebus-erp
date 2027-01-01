namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة هـ: خطة الزيوت السنوية على التقويم — تُسقط دورة كل بند زيت (بالأيام) على شهور السنة
/// من تاريخ آخر تنفيذ. البند الذي له دورة كيلومترات فقط لا يُخترع له تاريخ؛ يُعلَن أنه يحتاج كيلومترات.
/// </summary>
public static class OilPlan
{
    public sealed record Entry(int BusId, string BusNumber, string ItemType, DateTime DueDateUtc, bool Overdue);

    public sealed record Row(int BusId, string BusNumber, string ItemType, int DaysInterval, DateTime? FirstDueUtc, int Occurrences, bool HasTimeInterval);

    public static bool IsOil(string itemType)
        => (itemType ?? string.Empty).Contains("زيت") || (itemType ?? string.Empty).Contains("فلتر زيت");

    /// <summary>بنود الزيت لكل حافلة مع أول استحقاق وعدد مرات الاستحقاق داخل السنة.</summary>
    public static IReadOnlyList<Row> Rows(IEnumerable<Domain.PreventivePlan> plans,
        IReadOnlyDictionary<int, string> busNumbers, int year, DateTime nowUtc)
    {
        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);
        return plans
            .Where(p => p.IsActive && IsOil(p.ItemType))
            .Select(p =>
            {
                var name = busNumbers.TryGetValue(p.BusId, out var n) ? n : "#" + p.BusId;
                if (p.DaysInterval <= 0)
                    return new Row(p.BusId, name, p.ItemType, p.DaysInterval, null, 0, false);
                var due = p.LastDoneAtUtc?.AddDays(p.DaysInterval) ?? nowUtc;
                var count = 0;
                for (var d = due; d < yearEnd; d = d.AddDays(p.DaysInterval))
                    if (d >= yearStart) count++;
                return new Row(p.BusId, name, p.ItemType, p.DaysInterval, due, count, true);
            })
            .OrderBy(r => r.FirstDueUtc ?? DateTime.MaxValue)
            .ThenBy(r => r.BusNumber)
            .ToList();
    }

    /// <summary>الاستحقاقات الفعلية داخل سنة معيّنة (للعرض على الشهور).</summary>
    public static IReadOnlyList<Entry> Entries(IEnumerable<Domain.PreventivePlan> plans,
        IReadOnlyDictionary<int, string> busNumbers, int year, DateTime nowUtc)
    {
        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);
        var list = new List<Entry>();
        foreach (var p in plans.Where(p => p.IsActive && IsOil(p.ItemType) && p.DaysInterval > 0))
        {
            var name = busNumbers.TryGetValue(p.BusId, out var n) ? n : "#" + p.BusId;
            var due = p.LastDoneAtUtc?.AddDays(p.DaysInterval) ?? nowUtc;
            for (var d = due; d < yearEnd; d = d.AddDays(p.DaysInterval))
                if (d >= yearStart) list.Add(new Entry(p.BusId, name, p.ItemType, d, d < nowUtc));
        }
        return list.OrderBy(e => e.DueDateUtc).ToList();
    }
}
