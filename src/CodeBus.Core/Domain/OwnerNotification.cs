namespace CodeBus.Core.Domain;

/// <summary>
/// تنبيه للمالك (بند ٨) وتقرير ليلي (بند ٧). ملحق فقط: يُقرأ ويُعلَّم كمقروء، ولا يُحذف.
/// </summary>
public class OwnerNotification
{
    public int Id { get; set; }
    public DateTime AtUtc { get; set; }
    /// <summary>cancel · treasury_diff · price_change · unlock · backup_fail · nightly</summary>
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    /// <summary>info · warn · critical</summary>
    public string Severity { get; set; } = "info";
    /// <summary>مكتب الحدث: فارغ = حدث عام (يراه المالك فقط). المدير يرى أحداث مكاتبه فقط.</summary>
    public int? OfficeId { get; set; }
    public DateTime? ReadAtUtc { get; set; }

    // أمر المالك ٢٨ ديسمبر: «كل تنبيه يسمّي صاحبه» — مرجع الحدث نفسه ليُفتح بضغطة.
    /// <summary>نوع المرجع: trip · ticket · invoice · shift · none</summary>
    public string? RefType { get; set; }
    /// <summary>معرّف المرجع داخل نوعه.</summary>
    public int? RefId { get; set; }
}
