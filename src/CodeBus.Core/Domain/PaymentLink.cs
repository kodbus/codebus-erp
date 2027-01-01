namespace CodeBus.Core.Domain;

/// <summary>
/// البند ٨٠ — حجز تليفوني برابط دفع: الموظف يحجز للعميل على التليفون، ويُرسل له رابطًا يدفع منه.
/// الرابط رمز عشوائي غير قابل للتخمين، مربوط بتذكرة واحدة وبالمبلغ المتبقي عليها، وله مهلة.
/// لا يحرّك الرابط أي مال بنفسه: العميل يحوّل على محفظة المكتب أو إنستاباي، ويؤكّد المكتب الاستلام
/// من شاشة التذكرة كالمعتاد — فالمال لا يدخل الخزينة إلا بيد موظف.
/// </summary>
public class PaymentLink
{
    public int Id { get; set; }
    /// <summary>الرمز العام في الرابط (عشوائي ١٨ حرفًا).</summary>
    public string Token { get; set; } = string.Empty;
    public int TicketId { get; set; }
    /// <summary>المبلغ المطلوب وقت إنشاء الرابط (للعرض والمراجعة؛ الحساب الفعلي من التذكرة).</summary>
    public decimal Amount { get; set; }
    public int? OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    /// <summary>وقت ما قال العميل إنه حوّل المبلغ (إقرار، لا سداد).</summary>
    public DateTime? ClaimedAtUtc { get; set; }
    /// <summary>ملاحظة العميل مع الإقرار — مثال: رقم عملية التحويل.</summary>
    public string? ClaimNote { get; set; }
    public int CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }

    /// <summary>صورة/ملف إثبات التحويل الذي رفعه العميل من صفحة الدفع (أمر المالك ١ يناير).</summary>
    public string? ProofPath { get; set; }
    public DateTime? ProofUploadedAtUtc { get; set; }

    /// <summary>قرار المكتب: وقت التأكيد ومن أكّده، أو وقت الرفض وسببه.</summary>
    public DateTime? ConfirmedAtUtc { get; set; }
    public string? ConfirmedBy { get; set; }
    public DateTime? RejectedAtUtc { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>طريقة الدفع التي اختارها العميل: wallet / instapay / transfer (أمر المالك ١ يناير).</summary>
    public string? PaymentMethod { get; set; }
    /// <summary>المبلغ الذي يقول العميل إنه حوّله — يُقارن بالمطلوب ويُظهر الفرق للموظف.</summary>
    public decimal? DeclaredAmount { get; set; }
    /// <summary>المبلغ الذي أكّده الموظف فعلًا (قد يختلف عن المطلوب بموافقة بشرية).</summary>
    public decimal? ConfirmedAmount { get; set; }

    /// <summary>كود دفع قصير يظهر للعميل ويُكتب في ملاحظة التحويل لمطابقة التحويل بتذكرته (أمر المالك ١ يناير).</summary>
    public string? Code { get; set; }
    /// <summary>رقم محفظة العميل كما كتبه الموظف (لإرسال الرابط على واتساب).</summary>
    public string? CustomerWallet { get; set; }
    /// <summary>رقم إنستاباي العميل.</summary>
    public string? CustomerInsta { get; set; }
    /// <summary>اسم العميل كما كتبه الموظف (أمر المالك ١٢:٥٢).</summary>
    public string? CustomerName { get; set; }
    /// <summary>حذف/إلغاء الرابط بيد المالك (أمر ١:٣٦): يُخفى من الجداول ويتوقف عمله، ولا يُمسح سند قبض مؤكَّد.</summary>
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }
}
