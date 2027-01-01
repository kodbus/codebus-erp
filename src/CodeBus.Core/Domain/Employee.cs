namespace CodeBus.Core.Domain;

/// <summary>
/// موظف في مكتب: هو من يحصّل نقد التذاكر ويسلّمه للخزينة.
/// له رقم PIN للتحقق عند الحضور لاحقًا، والراتب يُستخدم في المرتبات.
/// </summary>
public class Employee
{
    public int Id { get; set; }

    /// <summary>معرّف الموظف في النظام القديم — يُحفظ حتى لا تضيع هوية أي موظف عند النقل.</summary>
    public string? ExternalId { get; set; }

    public string FullName { get; set; } = string.Empty;
    public string Job { get; set; } = "موظف حجز";
    public int? OfficeId { get; set; }
    public Office? Office { get; set; }
    public decimal Salary { get; set; }

    /// <summary>البدلات الشهرية (تُضاف للأساسي في جدول المرتبات).</summary>
    public decimal Allowances { get; set; }
    public string? Phone { get; set; }
    public string? NationalId { get; set; }

    /// <summary>رقم سري قصير للتحقق من الحضور (اختياري).</summary>
    public string? Pin { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>حساب المستخدم المرتبط بهذا الموظف (اختياري) — يُربَط من شاشة الموظفين.</summary>
    public int? UserId { get; set; }

    /// <summary>الفريق الذي يتبعه الموظف (البند ٥٣).</summary>
    public int? TeamId { get; set; }

    /// <summary>تاريخ التعيين (البند ٥٧) — يُستخدم في حساب سنوات الخدمة.</summary>
    public DateTime? HireDate { get; set; }

    /// <summary>بداية ونهاية وردية الموظف بصيغة HH:mm — القديمة: e.st/e.en، وإن كانت فارغة يُستخدم الجدول العام 09:00–01:00.</summary>
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
