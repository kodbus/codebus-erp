namespace CodeBus.Core.Domain;

/// <summary>
/// وردية موظف في يوم (البند ٤٨): صباحي · مسائي · ليلي · راحة.
/// جدول أسبوعي يُحفظ كوحدة واحدة، ولا يمسّ المال ولا الحضور.
/// </summary>
public class ShiftPlan
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    /// <summary>تاريخ اليوم yyyy-MM-dd (بتوقيت القاهرة).</summary>
    public string Date { get; set; } = string.Empty;
    /// <summary>morning · evening · night · off</summary>
    public string ShiftType { get; set; } = "off";
    public string? Note { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public int UpdatedByUserId { get; set; }

    public static readonly string[] Types = { "morning", "evening", "night", "off" };

    public static string TypeName(string t) => t switch
    {
        "morning" => "صباحي",
        "evening" => "مسائي",
        "night" => "ليلي",
        _ => "راحة"
    };
}

/// <summary>
/// إجازة موظف (البند ٤٨): طلب بتاريخ من/إلى ونوع وحالة. الاعتماد أو الرفض يغيّر الحالة فقط، ولا يُحذف الطلب.
/// </summary>
public class EmployeeLeave
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    /// <summary>annual · sick · unpaid · other</summary>
    public string Kind { get; set; } = "annual";
    /// <summary>pending · approved · rejected</summary>
    public string Status { get; set; } = "pending";
    public string? Note { get; set; }
    /// <summary>اعتماد أول في سلسلة موافقات من خطوتين (البند ٥٠).</summary>
    public string? FirstApprovedBy { get; set; }
    public DateTime? FirstApprovedAtUtc { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static readonly string[] Kinds = { "annual", "sick", "unpaid", "other" };

    public static string KindName(string k) => k switch
    {
        "sick" => "مرضية",
        "unpaid" => "بدون أجر",
        "other" => "أخرى",
        _ => "سنوية"
    };

    public static string StatusName(string s) => s switch
    {
        "approved" => "معتمدة",
        "rejected" => "مرفوضة",
        "pending_owner" => "بانتظار اعتماد المالك",
        _ => "قيد الطلب"
    };
}
