using CodeBus.Core.Domain;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ١٥ من منظومة الصيانة (أمر المالك ٢٨ ديسمبر): تنبيه القطعة التي وصلت الحد الأدنى،
/// وطلب شراء جاهز بضغطة واحدة.
/// حساب فقط: يقرأ الأصناف وحركات المخزن ويجهّز ورقة الطلب. لا ينشئ التزامًا ولا يشتري ولا يعدّل رصيدًا.
/// </summary>
public static class PurchaseRequestService
{
    /// <summary>سطر الطلب: القطعة، رصيدها، حدّها، الكمية المقترحة، وتقدير التكلفة بسعر الصنف.</summary>
    public sealed record Need(int PartId, string Name, string? Code, int Quantity, int MinQuantity,
        int Suggested, decimal UnitPrice, decimal EstimatedCost, string? Supplier, DateTime? LastInUtc)
    {
        /// <summary>سبب الظهور في الطلب — نص واحد يفهمه المشتري.</summary>
        public string Reason => Quantity <= 0 ? "نفدت الكمية" : "تحت الحد الأدنى";
    }

    public sealed record Request(IReadOnlyList<Need> Rows, DateTime AtUtc)
    {
        public decimal EstimatedTotal => decimal.Round(Rows.Sum(r => r.EstimatedCost), 2);
        public int PartsCount => Rows.Count;
        public int PiecesCount => Rows.Sum(r => r.Suggested);
    }

    /// <summary>
    /// القطعة تستحق الطلب إذا كان لها حد أدنى أكبر من صفر ورصيدها عند الحد أو تحته.
    /// الكمية المقترحة ترفع الرصيد إلى ضعف الحد الأدنى (بحد أدنى قطعة واحدة) — رقم ظاهر للمالك لا مخفي.
    /// </summary>
    public static bool IsLow(Part p) => p.MinQuantity > 0 && p.Quantity <= p.MinQuantity;

    public static int SuggestedQuantity(Part p) => Math.Max(1, p.MinQuantity * 2 - p.Quantity);

    /// <summary>يبني الطلب من الأصناف وحركات المخزن (آخر توريد لكل قطعة يعطي المورّد وتاريخ آخر توريد).</summary>
    public static Request Build(IEnumerable<Part> parts, IEnumerable<PartMove> moves, DateTime atUtc)
    {
        var lastIn = moves.Where(m => m.Type == "in")
            .GroupBy(m => m.PartId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.AtUtc).First());

        var rows = parts.Where(IsLow)
            .OrderBy(p => p.Quantity <= 0 ? 0 : 1)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .Select(p =>
            {
                var suggested = SuggestedQuantity(p);
                lastIn.TryGetValue(p.Id, out var mv);
                return new Need(p.Id, p.Name, p.Code, p.Quantity, p.MinQuantity, suggested, p.UnitPrice,
                    decimal.Round(suggested * p.UnitPrice, 2),
                    string.IsNullOrWhiteSpace(mv?.Note) ? null : mv!.Note!.Trim(), mv?.AtUtc);
            })
            .ToList();

        return new Request(rows, atUtc);
    }
}
