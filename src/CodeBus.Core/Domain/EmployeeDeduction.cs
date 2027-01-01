namespace CodeBus.Core.Domain;

/// <summary>
/// خصم أو جزاء على موظف (أمر main ٢٥ ديسمبر): مبلغ وسبب وشهر يُخصم فيه، يُخصم **مرة واحدة**
/// في كشف المرتبات تلقائيًا، ولا يُمنع الموظف من راتبه — يظهر سطرًا في الكشف.
/// </summary>
public class EmployeeDeduction
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public decimal Amount { get; set; }
    /// <summary>سبب الخصم/الجزاء (نص حر).</summary>
    public string Reason { get; set; } = string.Empty;
    /// <summary>الشهر الذي يُخصم فيه (yyyy-MM)؛ فراغه = أول كشف مرتبات بعد التسجيل.</summary>
    public string? Period { get; set; }
    public DateTime AtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    /// <summary>سطر الكشف الذي خُصم فيه (يُملأ عند الاعتماد) — يمنع الخصم مرتين.</summary>
    public int? AppliedInItemId { get; set; }
    /// <summary>نوعه: deduction خصم · penalty جزاء.</summary>
    public string Kind { get; set; } = "deduction";
}
