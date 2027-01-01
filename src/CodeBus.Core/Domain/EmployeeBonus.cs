namespace CodeBus.Core.Domain;

/// <summary>
/// البند ٥٨: مكافأة أو حافز لموظف. تُحفظ مسودة، ثم تُعتمد فإما تُصرف نقدًا من الخزينة،
/// وإما تُصرف مع مرتب شهر معيّن (تدخل صافي المرتب ثم تُعلَّم مصروفة عند اعتماد تشغيل المرتبات).
/// </summary>
public class EmployeeBonus
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string Kind { get; set; } = "حافز";
    public decimal Amount { get; set; }
    public string? Reason { get; set; }
    /// <summary>الشهر الذي تُصرف معه بصيغة yyyy-MM.</summary>
    public string ForMonth { get; set; } = string.Empty;
    /// <summary>مع المرتب (true) أو نقدًا من الخزينة (false).</summary>
    public bool WithPayroll { get; set; } = true;
    /// <summary>مسودة · معتمد.</summary>
    public string Status { get; set; } = "مسودة";
    public int? TreasuryTransactionId { get; set; }
    public int? JournalEntryId { get; set; }
    /// <summary>تشغيل المرتبات الذي صُرفت معه.</summary>
    public int? PaidInPayrollRunId { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public int? ApprovedByUserId { get; set; }
}
