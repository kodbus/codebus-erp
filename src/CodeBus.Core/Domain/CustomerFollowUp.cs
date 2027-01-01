namespace CodeBus.Core.Domain;

/// <summary>
/// متابعة عميل أو عميل محتمل (البند ٣٨): بطاقة بمرحلة وموعد إجراء تالٍ ومندوب مسؤول وملاحظات.
/// لا تمسّ المال ولا تُرحّل قيدًا؛ غرضها ألا يضيع عميل بين مكالمتين.
/// </summary>
public class CustomerFollowUp
{
    public int Id { get; set; }
    /// <summary>عميل مسجَّل (اختياري) — وإلا فالاسم والهاتف مكتوبان هنا.</summary>
    public int? CustomerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    /// <summary>lead · contacted · quoted · won · lost</summary>
    public string Stage { get; set; } = "lead";
    public int? AssignedUserId { get; set; }
    public string? AssignedName { get; set; }
    /// <summary>موعد الإجراء التالي.</summary>
    public DateTime? NextActionAtUtc { get; set; }
    public string? NextAction { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastTouchedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public int? OfficeId { get; set; }

    public static readonly string[] Stages = { "lead", "contacted", "quoted", "won", "lost" };

    public static string StageName(string s) => s switch
    {
        "contacted" => "تم التواصل",
        "quoted" => "أُرسل عرض",
        "won" => "عميل مغلق (تم)",
        "lost" => "خسِر",
        _ => "عميل محتمل"
    };
}
