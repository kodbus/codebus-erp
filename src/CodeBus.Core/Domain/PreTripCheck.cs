namespace CodeBus.Core.Domain;

/// <summary>
/// «فحص ما قبل الإقلاع» (طلب المالك ٢٦ ديسمبر — الفكرة الأولى من خمس): نموذج يملؤه السائق أو المشرف
/// من الهاتف قبل الرحلة. لا يمنع إقلاع الرحلة ولا البيع — يوثّق وينبّه فقط. ولا يُحذف فحص أبدًا.
/// </summary>
public class PreTripCheck
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }

    /// <summary>اسم من فحص (السائق أو المشرف كما كتبه).</summary>
    public string? CheckedByName { get; set; }
    public int CheckedByUserId { get; set; }

    public DateTime StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    /// <summary>draft = ناقص بنود · complete = كل البنود مملوءة · incomplete = فيه ملاحظة أو تالف.</summary>
    public string Status { get; set; } = "draft";

    /// <summary>مسار صورة الفحص (الدفعة ب): تُرفع مع الفحص ويُوقَّع عليه — لا رحلة بلا فحص مصوَّر.</summary>
    public string? PhotoPath { get; set; }

    /// <summary>توقيع من فحص (صورة توقيعه بالإصبع) — أمر المالك ٢٨ ديسمبر: «يوقّع عليها السائق من جواله قبل الإقلاع».</summary>
    public string? SignaturePath { get; set; }
    public DateTime? SignedAtUtc { get; set; }

    public int NotesCount { get; set; }
    public int FaultsCount { get; set; }

    /// <summary>ملخص الملاحظات والأعطال (يُقرأ في سجل الحافلة).</summary>
    public string? Summary { get; set; }

    public string StatusCode => string.IsNullOrWhiteSpace(Status) ? "draft" : Status!;

    public static string StatusName(string? s) => (s ?? "draft") switch
    {
        "complete" => "فحص مكتمل",
        "incomplete" => "فحص بملاحظات",
        _ => "فحص ناقص"
    };
}

/// <summary>بند واحد من بنود الفحص العشرة، بحالته وملاحظته.</summary>
public class PreTripCheckItem
{
    public int Id { get; set; }
    public int CheckId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>pending = لم يُملأ · ok = سليم · note = ملاحظة · fault = تالف.</summary>
    public string Status { get; set; } = "pending";
    public string? Note { get; set; }

    /// <summary>صورة البند نفسه (البنود الخمسة المصوّرة) — لا بند مصوَّر بلا صورة.</summary>
    public string? PhotoPath { get; set; }

    public static string StatusName(string? s) => (s ?? "pending") switch
    {
        "ok" => "سليم",
        "note" => "ملاحظة",
        "fault" => "تالف",
        _ => "لم يُفحص"
    };
}
