namespace CodeBus.Core.Domain;

/// <summary>حالة طلب الإجازة: معلَّق · موافقة المدير · معتمد · مرفوض · ملغى.</summary>
public enum LeaveStatus { Pending = 1, ManagerApproved = 2, Approved = 3, Rejected = 4, Cancelled = 5 }

public static class LeaveStatusNames
{
    public static string Of(LeaveStatus s) => s switch
    {
        LeaveStatus.ManagerApproved => "موافقة المدير — بانتظار المالك",
        LeaveStatus.Approved => "معتمد",
        LeaveStatus.Rejected => "مرفوض",
        LeaveStatus.Cancelled => "ملغى",
        _ => "معلَّق"
    };
}

/// <summary>
/// طلب إجازة (أمر main ٢٥ ديسمبر) بسلسلة موافقات: **مدير المكتب ثم المالك**.
/// إن كان مقدم الطلب مديرًا أو مالكًا تُتخطى خطوة المدير. لا حذف: إلغاء بحالة وسطر تدقيق.
/// </summary>
public class LeaveRequest
{
    public int Id { get; set; }
    /// <summary>رقم المستند: LV-yyyyMMdd-XXXX.</summary>
    public string Number { get; set; } = string.Empty;
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    /// <summary>annual · sick · unpaid · other</summary>
    public string Kind { get; set; } = "annual";
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public int Days { get; set; }
    public string? Reason { get; set; }
    public LeaveStatus Status { get; set; } = LeaveStatus.Pending;

    public DateTime? ManagerAtUtc { get; set; }
    public int? ManagerByUserId { get; set; }
    public DateTime? OwnerAtUtc { get; set; }
    public int? OwnerByUserId { get; set; }
    public string? DecisionNote { get; set; }
    public int OfficeId { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public static string KindName(string k) => k switch
    {
        "sick" => "مرضية",
        "unpaid" => "بدون أجر",
        "other" => "أخرى",
        _ => "سنوية"
    };
}
