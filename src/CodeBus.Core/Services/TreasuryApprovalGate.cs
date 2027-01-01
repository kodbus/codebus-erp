namespace CodeBus.Core.Services;

/// <summary>
/// بوابة سقف صرف الخزينة: صرف بمبلغ يساوي السقف أو يزيده يصير «طلب صرف» ينتظر اعتماد المدير،
/// ولا يخرج مال قبل الاعتماد. السقف صفر أو غير صالح = لا بوابة (سلوك اليوم حرفيًا).
/// </summary>
public static class TreasuryApprovalGate
{
    public static bool ShouldDefer(string? thresholdRaw, decimal amount)
    {
        if (amount <= 0m) return false;
        if (!decimal.TryParse((thresholdRaw ?? "").Trim(), out var threshold)) return false;
        if (threshold <= 0m) return false;
        return amount >= threshold;
    }
}
