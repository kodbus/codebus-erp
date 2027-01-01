namespace CodeBus.Core.Domain;

/// <summary>حالة تذكرة الصيانة (القديمة: مفتوحة/مغلقة).</summary>
public enum MaintenanceTicketStatus { Open = 1, Closed = 2, InProgress = 3 }

/// <summary>اسم الحالة بالعربي (مفتوحة · قيد العمل · منجزة).</summary>
public static class MaintenanceStatusNames
{
    public static string Of(MaintenanceTicketStatus s) => s switch
    {
        MaintenanceTicketStatus.Closed => "منجزة",
        MaintenanceTicketStatus.InProgress => "قيد العمل",
        _ => "مفتوحة"
    };
}

/// <summary>
/// تذكرة صيانة: مستند لكل مركبة (البند ١٣ في قائمة الفجوات) — نوع العطل، الفني ووقته،
/// القطع المصروفة من المخزون، التكلفة، والحالة. **بلا قيد محاسبي** في هذه المرحلة:
/// القيد يأتي من فاتورة الصيانة/المصروف المرتبط بها (البند ١٤) أو من الصيانة الدورية (البند ١٥).
/// </summary>
public class MaintenanceTicket
{
    public int Id { get; set; }
    /// <summary>رقم المستند: MT-yyyyMMdd-XXXX.</summary>
    public string Number { get; set; } = string.Empty;
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    /// <summary>نوع العطل (البند ١٦: أنواع أعطال).</summary>
    public string FaultType { get; set; } = "عام";
    public string? Description { get; set; }
    /// <summary>مسار صورة أو تسجيل صوتي أُرفق مع بلاغ العطل (يُحفظ في App_Data/faults).</summary>
    public string? ReportMediaPath { get; set; }

    /// <summary>السائق الذي أبلغ (الدفعة ب) — يُربط بالبلاغ فيُحسب له التبليغ المبكر.</summary>
    public int? ReportedByDriverId { get; set; }

    /// <summary>إخفاء البلاغ من القوائم بلا حذف (أمر المالك وحده) — الصف يبقى في السجل.</summary>
    public DateTime? HiddenAtUtc { get; set; }
    public string? HiddenBy { get; set; }
    public bool IsHidden => HiddenAtUtc is not null;
    /// <summary>مَن أبلغ عن العطل (اسم السائق أو المشرف) — البلاغ من الميدان لا من مكتب.</summary>
    public string? ReportedByName { get; set; }
    /// <summary>الورشة التي نفّذت العمل (البند ٤ و١٣: مقارنة الورش وتكلفتها ونسبة رجوع العطل).</summary>
    public string? Workshop { get; set; }
    /// <summary>الفني الذي نفّذ العمل.</summary>
    /// <summary>الدفعة ج: «تم الإصلاح» من جوال الميكانيكي — ملاحظة الفني وصورة الإصلاح ووقته.</summary>
    public string? RepairNote { get; set; }
    public string? RepairMediaPath { get; set; }
    public DateTime? RepairedAtUtc { get; set; }
    public string? RepairedByName { get; set; }

    public string? TechnicianName { get; set; }
    /// <summary>وقت العمل عند الفني (البند ١٦: الفنيون وأوقاتهم).</summary>
    public DateTime? TechnicianAtUtc { get; set; }
    public int? OdometerKm { get; set; }
    /// <summary>أجرة العمل/الفني — تُسجَّل على التذكرة وتظهر في تحليلات المركبة.</summary>
    public decimal LaborCost { get; set; }
    /// <summary>قيمة القطع المصروفة (محسوبة من سطور القطع).</summary>
    public decimal PartsCost { get; set; }
    /// <summary>قيمة فواتير الصيانة والمصاريف المرتبطة بالتذكرة (البند ١٤).</summary>
    public decimal DocsCost { get; set; }
    public decimal TotalCost => decimal.Round(LaborCost + PartsCost + DocsCost, 2);
    public MaintenanceTicketStatus Status { get; set; } = MaintenanceTicketStatus.Open;
    public DateTime OpenedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public int? ClosedByUserId { get; set; }
    public string? Note { get; set; }
    public int CreatedByUserId { get; set; }
    public List<MaintenanceTicketPart> Parts { get; set; } = new();

    /// <summary>تذكرة صيانة دورية (البند ١٥): تُفتح من نوع صيانة دوري وتحتاج موافقة قبل الإغلاق والترحيل.</summary>
    public bool IsScheduled { get; set; }
    /// <summary>نوع الصيانة الدورية (تغيير زيت · فلاتر …).</summary>
    public string? MaintType { get; set; }
    /// <summary>حالة الموافقة: 0 بلا · 1 مطلوبة (معلَّقة) · 2 معتمدة · 3 مرفوضة.</summary>
    public int ApprovalStatus { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    /// <summary>قيد الترحيل التلقائي عند الاعتماد (مركز التكلفة = مركز تكلفة المركبة).</summary>
    public int? JournalEntryId { get; set; }

    /// <summary>أنواع الأعطال المقترحة في النموذج (البند ١٦) — نص حر أيضًا.</summary>
    public static readonly string[] FaultTypes =
    {
        "محرك", "كهرباء", "فرامل", "إطارات", "تكييف", "زيت وفلاتر", "صندوق سرعات", "تعليق", "هيكل", "عام"
    };
}

/// <summary>سطر قطعة مصروفة في تذكرة صيانة (تُخصم من المخزون وتُسجَّل حركة إخراج).</summary>
public class MaintenanceTicketPart
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public int PartId { get; set; }
    public string PartName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineTotal => decimal.Round(UnitPrice * Quantity, 2);
    public DateTime AtUtc { get; set; }
    /// <summary>نهاية ضمان هذه القطعة كما صُرفت (تاريخ الصرف + مدة ضمان الصنف). NULL = بلا ضمان.</summary>
    public DateTime? WarrantyUntilUtc { get; set; }
    public int UserId { get; set; }
}

/// <summary>
/// مستند تكلفة مرتبط بتذكرة صيانة (البند ١٤): فاتورة صيانة أو مصروف آخر يحمل التكلفة
/// ويُرحَّل قيدًا متوازنًا: مدين حساب المصروف / دائن خزينة المكتب (مدفوع) أو الموردين (آجل).
/// </summary>
public class MaintenanceCostDoc
{
    public int Id { get; set; }
    /// <summary>رقم المستند: MI-yyyyMMdd-XXXX للفاتورة · ME-yyyyMMdd-XXXX للمصروف.</summary>
    public string Number { get; set; } = string.Empty;
    /// <summary>invoice = فاتورة صيانة · expense = مصروف آخر.</summary>
    public string Kind { get; set; } = "invoice";
    public string DocDate { get; set; } = string.Empty;
    public int? TicketId { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    public int? SupplierId { get; set; }
    public string? SupplierName { get; set; }
    public decimal Amount { get; set; }
    /// <summary>حساب المصروف المدين: 5020 صيانة مركبات · 5030 قطع غيار · 5060 مصاريف إدارية.</summary>
    public string AccountCode { get; set; } = "5020";
    public bool PaidNow { get; set; } = true;
    public int? JournalEntryId { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static readonly (string Code, string Name)[] Accounts =
    {
        ("5020", "صيانة مركبات"), ("5030", "قطع غيار"), ("5060", "مصاريف إدارية")
    };
}
