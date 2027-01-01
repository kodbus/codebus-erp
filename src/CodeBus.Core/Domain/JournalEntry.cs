namespace CodeBus.Core.Domain;

/// <summary>
/// قيد في دفتر اليومية: طرفان أو أكثر، مجموعهما مدين = مجموعهما دائن دائمًا.
/// القيود لا تُحذف ولا تُعدَّل بعد قفل الفترة.
/// </summary>
public class JournalEntry
{
    public int Id { get; set; }

    /// <summary>تاريخ القيد بتوقيت القاهرة بصيغة yyyy-MM-dd — هو تاريخ المطابقة والتقفيل.</summary>
    public string EntryDate { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public string Memo { get; set; } = string.Empty;

    /// <summary>مصدر القيد: ticket / refund / cash / collect / transfer / manual / adjust.</summary>
    public string SourceType { get; set; } = "manual";
    public string? SourceId { get; set; }
    public int? OfficeId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;

    /// <summary>مركز التكلفة (طلب المالك ٢٤ ديسمبر): الحافلة/الخط الذي يخصه القيد، يُملأ تلقائيًا من الرحلة.</summary>
    public string? CostCenter { get; set; }

    /// <summary>الشركة صاحبة القيد (البند ١٠) — شركة واحدة الآن، والبنية تسمح بالإضافة.</summary>
    public int CompanyId { get; set; }
    public List<JournalLine> Lines { get; set; } = new();
}

/// <summary>سطر قيد: حساب ومبلغ مدين أو دائن.</summary>
public class JournalLine
{
    public int Id { get; set; }
    public int JournalEntryId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string Memo { get; set; } = string.Empty;
}
