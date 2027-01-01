namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة هـ: الجرد بالباركود — يقارن ما عُدّ فعلًا بما في النظام ويعطي الفرق وقيمته،
/// بلا تعديل تلقائي لأي رصيد: الفرق يُعرض على المالك وهو يقرر التسوية.
/// </summary>
public static class StockCount
{
    public sealed record Line(int PartId, string Name, string? Barcode, int SystemQty, int CountedQty, decimal UnitPrice)
    {
        public int Diff => CountedQty - SystemQty;
        public decimal DiffValue => decimal.Round(Diff * UnitPrice, 2);
        public bool Match => Diff == 0;
    }

    public sealed record Summary(int Lines, int Matched, int Short, int Surplus, decimal NetValue);

    /// <summary>يبني سطور الجرد من العدّ المُدخل: كل صنف عُدّ أو ظهر في النظام.</summary>
    public static IReadOnlyList<Line> Build(IEnumerable<Domain.Part> parts, IReadOnlyDictionary<int, int> counted)
        => parts
            .Where(p => p.IsActive)
            .Select(p => new Line(p.Id, p.Name, p.Barcode, p.Quantity,
                counted.TryGetValue(p.Id, out var c) ? c : p.Quantity, p.UnitPrice))
            .Where(l => counted.ContainsKey(l.PartId) || l.SystemQty != 0)
            .OrderByDescending(l => Math.Abs(l.DiffValue))
            .ThenBy(l => l.Name)
            .ToList();

    public static Summary Summarize(IReadOnlyList<Line> lines) => new(
        lines.Count,
        lines.Count(l => l.Match),
        lines.Count(l => l.Diff < 0),
        lines.Count(l => l.Diff > 0),
        decimal.Round(lines.Sum(l => l.DiffValue), 2));
}
