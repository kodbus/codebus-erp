namespace CodeBus.Core.Domain;

/// <summary>
/// حركة نقاط راكب (قرار المالك ٢٥ ديسمبر، نُفِّذ بأمر main): **نقطة لكل تذكرة مدفوعة**،
/// و١٠ نقاط = ٥٪ خصم على التذكرة التالية. لا نقاط لتذكرة ملغاة أو مستردة (تُعكس الحركة)،
/// ولكل حركة سطر تدقيق. النقاط تُنسب إلى رقم هاتف الراكب.
/// </summary>
public class LoyaltyPoint
{
    public int Id { get; set; }
    /// <summary>رقم هاتف الراكب (مفتاح الرصيد) — التذاكر بلا رقم لا تُجمَع لها نقاط.</summary>
    public string Phone { get; set; } = string.Empty;
    public int? CustomerId { get; set; }
    public int? TicketId { get; set; }
    /// <summary>موجب = اكتساب، سالب = عكس أو استبدال.</summary>
    public int Points { get; set; }
    /// <summary>earn · reverse · redeem</summary>
    public string Kind { get; set; } = "earn";
    public string? Reason { get; set; }
    public DateTime AtUtc { get; set; }
    public int UserId { get; set; }
}
