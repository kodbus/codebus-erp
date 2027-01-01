namespace CodeBus.Core.Domain;

/// <summary>
/// حضور موظف في يوم: دخول وخروج، ودقائق التأخير والانصراف المبكر، والخصم المحسوب منها.
/// السجل لا يُحذف: الإلغاء يحتاج سببًا ويبقى أثرًا.
/// </summary>
public class AttendanceRecord
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int OfficeId { get; set; }

    /// <summary>تاريخ اليوم بتوقيت القاهرة بصيغة yyyy-MM-dd.</summary>
    public string Date { get; set; } = string.Empty;

    public DateTime? CheckInAtUtc { get; set; }
    public DateTime? CheckOutAtUtc { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyMinutes { get; set; }
    public decimal Deduction { get; set; }

    /// <summary>طريقة التسجيل: qr (مسح المشرف) أو pin (رقم الموظف) أو manual (يدوي).</summary>
    public string Source { get; set; } = "manual";

    public string? Note { get; set; }
    public int CreatedByUserId { get; set; }
    public bool IsVoid { get; set; }
    public string? VoidReason { get; set; }
}
