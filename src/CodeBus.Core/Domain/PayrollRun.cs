namespace CodeBus.Core.Domain;

/// <summary>
/// تشغيل مرتبات شهر: مسودة تُحسب من الراتب والخصومات والسلف، ثم تُعتمد وتُرحَّل
/// فتصبح لكل موظف حركة خزينة «خارج» وقيد يومية متوازن. لا ترحيل بلا اعتماد المالك.
/// </summary>
public class PayrollRun
{
    public int Id { get; set; }

    /// <summary>الشهر بصيغة yyyy-MM.</summary>
    public string Period { get; set; } = string.Empty;
    public int? OfficeId { get; set; }
    public string Status { get; set; } = "draft";
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime? ApprovedAtUtc { get; set; }
    public string? ApprovedBy { get; set; }
    public decimal TotalNet { get; set; }
    public List<PayrollItem> Items { get; set; } = new();
}

/// <summary>سطر مرتب موظف داخل تشغيل شهر.</summary>
public class PayrollItem
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public decimal BaseSalary { get; set; }
    public decimal Deductions { get; set; }
    public decimal Advances { get; set; }
    public decimal Net { get; set; }

    /// <summary>البدلات الشهرية — عمود «البدلات» في القديمة.</summary>
    public decimal Allowances { get; set; }

    /// <summary>أيام الغياب في الشهر (المتوقع − الحضور) — عمود «غياب (يوم)» في القديمة.</summary>
    public int AbsenceDays { get; set; }

    /// <summary>دقائق التأخير في الشهر (من الحضور) — عمود «تأخير (د)» في القديمة.</summary>
    public int LateMinutes { get; set; }

    /// <summary>عمولة البيع (البند ٥١) — نسبة من مبيعات الموظف في الشهر.</summary>
    public decimal Commission { get; set; }

    /// <summary>المكافآت المعتمدة لشهر المرتب (البند ٥٨) — تُضاف للصافي.</summary>
    public decimal Bonuses { get; set; }

    /// <summary>خصم التأمينات محسوبًا من نسبة التأمينات المحفوظة (حصة الموظف).</summary>
    public decimal Insurance { get; set; }

    /// <summary>حصة الشركة في التأمينات (نسبة من الراتب الأساسي) — تُصرف مصروفًا وتُرحَّل على حساب التأمينات المستحقة.</summary>
    public decimal CompanyInsurance { get; set; }

    /// <summary>قيد التأمينات (حصة الموظف + حصة الشركة) على حساب التأمينات المستحقة.</summary>
    public int? InsuranceJournalEntryId { get; set; }

    public int? TreasuryTransactionId { get; set; }
    public int? JournalEntryId { get; set; }
}

/// <summary>سلفة موظف: تُخصم من مرتبه مرة واحدة عند أول تشغيل بعد تاريخها.</summary>
public class EmployeeAdvance
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public decimal Amount { get; set; }
    public DateTime GivenAtUtc { get; set; }
    public string? Note { get; set; }
    public int? DeductedInItemId { get; set; }
    public int CreatedByUserId { get; set; }

    /// <summary>عدد الأقساط (أمر المالك ٢٥ ديسمبر) — قسط شهري واحد على الأقل.</summary>
    public int Installments { get; set; } = 1;
    /// <summary>قيمة القسط الشهري = المبلغ ÷ عدد الأقساط (يُقرَّب لأعلى قرش).</summary>
    public decimal MonthlyAmount { get; set; }
    /// <summary>الرصيد المتبقي من السلفة — يتناقص مع كل كشف مرتبات معتمد.</summary>
    public decimal Remaining { get; set; }
    /// <summary>أول شهر يُخصم فيه القسط (yyyy-MM) — افتراضيًا الشهر التالي لتاريخ السلفة.</summary>
    public string? StartPeriod { get; set; }
}
