namespace CodeBus.Core.Services;

/// <summary>
/// الدفعة هـ: سياسة الصرف على الصيانة — حد شهري لكل حافلة، وحد اعتماد المالك فوق مبلغ.
/// الحساب هنا (بلا قاعدة) ليُختبر ويُقرأ في الشاشة والتذكرة معًا.
/// </summary>
public static class MaintenancePolicy
{
    /// <summary>مفتاح الإعداد: الحد الشهري لكل حافلة (٠ = بلا حد).</summary>
    public const string MonthlyLimitKey = "maint.monthlyLimitPerBus";

    /// <summary>مفتاح الإعداد: فوق هذا المبلغ لا يُغلق أمر الشغل إلا باعتماد المالك (٠ = بلا حد).</summary>
    public const string OwnerApprovalKey = "maint.ownerApprovalOver";

    public sealed record MonthlyStatus(int BusId, string BusNumber, decimal Limit, decimal Spent)
    {
        public bool HasLimit => Limit > 0m;
        public bool Over => HasLimit && Spent > Limit;
        public int Pct => HasLimit ? (int)Math.Round(100m * Spent / Limit) : 0;
    }

    public static decimal ParseLimit(string? raw)
        => decimal.TryParse((raw ?? string.Empty).Trim(), out var v) && v > 0m ? decimal.Round(v, 2) : 0m;

    public static IReadOnlyList<MonthlyStatus> Evaluate(IEnumerable<(int BusId, string BusNumber)> buses,
        decimal limit, IEnumerable<(int BusId, decimal Cost)> monthCosts)
    {
        var spent = monthCosts.GroupBy(c => c.BusId).ToDictionary(g => g.Key, g => g.Sum(x => x.Cost));
        return buses
            .Select(b => new MonthlyStatus(b.BusId, b.BusNumber, limit, spent.TryGetValue(b.BusId, out var s) ? decimal.Round(s, 2) : 0m))
            .OrderByDescending(x => x.Over)
            .ThenByDescending(x => x.Pct)
            .ThenBy(x => x.BusNumber)
            .ToList();
    }

    /// <summary>هل تحتاج هذه التكلفة اعتماد المالك؟ (الحد ٠ = لا حاجة دائمًا).</summary>
    public static bool NeedsOwnerApproval(decimal totalCost, decimal threshold)
        => threshold > 0m && totalCost > threshold;
}
