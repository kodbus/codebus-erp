namespace CodeBus.Core.Domain;

/// <summary>
/// وضع القراءة فقط التلقائي لمكتب (البند ٣، أمر المالك ٣١ ديسمبر):
/// مكتب انتهى يومه وظهر فرق مؤكَّد بين الخزنة والوردية/القيود يُغلق عليه البيع تلقائيًا،
/// والقراءة والطباعة تعملان كما هي. الفتح بيد المالك وحده وبسبب مكتوب، وكل فتح وإغلاق مسجَّل.
/// </summary>
public class OfficeReadOnly
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;

    /// <summary>اليوم المكتمل الذي ظهر فيه الفرق بصيغة yyyy-MM-dd (توقيت القاهرة).</summary>
    public string Day { get; set; } = string.Empty;

    /// <summary>الفرق المؤكَّد الذي أغلق البيع (موجب = الخزنة أكبر).</summary>
    public decimal DiffAmount { get; set; }

    /// <summary>نص السبب كما يُعرض للمالك: أي حساب اختلف وبكم.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>من فعّله: auto (الفحص التلقائي) أو owner (بيد المالك).</summary>
    public string Source { get; set; } = "auto";

    public DateTime ActivatedAtUtc { get; set; }
    public int? ActivatedByUserId { get; set; }
    public string ActivatedByName { get; set; } = string.Empty;

    /// <summary>كانت هناك وردية مفتوحة وقت التفعيل: أُغلق البيع ولم تُغلق الوردية، وأُشعر المالك.</summary>
    public bool ShiftOpenAtActivation { get; set; }

    public DateTime? ReleasedAtUtc { get; set; }
    public int? ReleasedByUserId { get; set; }
    public string? ReleasedByName { get; set; }
    public string? ReleaseReason { get; set; }

    public bool IsActive => ReleasedAtUtc is null;
}

/// <summary>
/// سطر فحص لوضع القراءة: كل مرة يُحسب فيها فرق اليوم يُسجَّل هنا،
/// ولا يُغلق البيع إلا إذا اتفق حسابان مستقلان على نفس الفرق في فحصين متباعدين (ليس فرقًا عابرًا).
/// </summary>
public class OfficeReadOnlyCheck
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string Day { get; set; } = string.Empty;

    /// <summary>الحساب الأول: مجموع التحكم اليومي (خزنة − وردية).</summary>
    public decimal DiffFirst { get; set; }
    /// <summary>الحساب الثاني المستقل: إعادة جمع مباشرة من الجداول (خزنة − وردية).</summary>
    public decimal DiffSecond { get; set; }
    public bool Agreed { get; set; }
    public DateTime CheckedAtUtc { get; set; }
}
