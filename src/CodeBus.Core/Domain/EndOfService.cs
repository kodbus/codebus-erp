namespace CodeBus.Core.Domain;

/// <summary>
/// البند ٥٧: تسوية نهاية خدمة موظف — أجر إجازات متبقية + مكافأة نهاية الخدمة + مستحقات أخرى − خصومات.
/// تُحفظ مسودة أولًا، ثم تُعتمد فتُصرف من الخزينة بقيد تلقائي على حساب الأجور.
/// </summary>
public class EndOfService
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public string EmployeeName { get; set; } = string.Empty;

    /// <summary>تاريخ التعيين (يُحفظ على ملف الموظف إن كان فارغًا).</summary>
    public DateTime HireDate { get; set; }
    public DateTime LastWorkingDate { get; set; }
    public string Reason { get; set; } = "استقالة";

    /// <summary>سنوات الخدمة محسوبة من تاريخ التعيين إلى آخر يوم عمل.</summary>
    public decimal YearsOfService { get; set; }
    public decimal MonthlySalary { get; set; }
    public decimal DailySalary { get; set; }

    /// <summary>رصيد إجازات متبقية بالأيام وأجرها.</summary>
    public decimal LeaveDays { get; set; }
    public decimal LeavePay { get; set; }

    /// <summary>عدد أيام المكافأة عن كل سنة خدمة (يُدخله المالك — لا قاعدة مثبّتة في الكود).</summary>
    public decimal GratuityDaysPerYear { get; set; }
    public decimal GratuityAmount { get; set; }
    public decimal OtherDues { get; set; }
    public decimal Deductions { get; set; }
    public decimal NetDues { get; set; }

    public string? Note { get; set; }
    /// <summary>مسودة · معتمد.</summary>
    public string Status { get; set; } = "مسودة";
    public int? TreasuryTransactionId { get; set; }
    public int? JournalEntryId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public int? ApprovedByUserId { get; set; }
}
