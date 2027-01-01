namespace CodeBus.Core.Domain;

/// <summary>
/// قراءة واحدة لأرصدة بتروآب (البند: تنبيه رصيد بتروآب). إضافة فقط بلا محو:
/// كل دورة جالب تُضيف صفًا، فيبقى تاريخ الأرصدة كاملًا ويمكن معرفة متى توقف المصدر.
/// </summary>
public class PetroAppBalance
{
    public int Id { get; set; }
    public DateTime AtUtc { get; set; }

    /// <summary>رصيد الشركة الرئيسي — من حقل wallet_balance في dashboard_data.</summary>
    public decimal? MainBalance { get; set; }

    /// <summary>إجمالي رصيد الشركة — يُجمع من أرصدة الفروع، ويُذكر مصدره في TotalSource.</summary>
    public decimal? TotalBalance { get; set; }

    /// <summary>كيف حُسب الإجمالي: اسم الحقل أو طريقة الجمع. فارغ إذا لم يُحسب.</summary>
    public string? TotalSource { get; set; }

    public string? SubscriptionName { get; set; }
    public DateTime? SubscriptionExpiry { get; set; }

    /// <summary>نص الرد كما وصل (يُحفظ للسجل فقط، لا يُعرض على أي شاشة).</summary>
    public string? RawJson { get; set; }

    /// <summary>هل نجحت القراءة؟ الفشل يُسجَّل بسببه ولا يُكتب صفر مكان الرصيد.</summary>
    public bool Ok { get; set; }
    public string? ErrorCode { get; set; }
}
