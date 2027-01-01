namespace CodeBus.Core.Services;

/// <summary>
/// قاعدة عرض الأزرار في شاشة الرحلة: كل زر موجود في النسخة القديمة يبقى ظاهرًا دائمًا.
/// إن لم يكن له عمل الآن يظهر معطّلًا بسبب مكتوب، ولا يُخفى أبدًا.
/// </summary>
public static class TripActionRules
{
    public sealed record RemittanceState(bool Visible, bool Enabled, string? Reason);

    /// <summary>زر «تحصيل من الموظفين»: ظاهر دائمًا؛ يُفعَّل فقط إذا كان على موظف مستحق.</summary>
    public static RemittanceState Remittance(int staffCount, decimal totalDue)
    {
        if (staffCount <= 0) return new RemittanceState(true, false, "لا يوجد موظفون على هذه الرحلة بعد");
        if (totalDue == 0m) return new RemittanceState(true, false, "لا يوجد مستحق على الموظفين");
        return new RemittanceState(true, true, null);
    }
}
