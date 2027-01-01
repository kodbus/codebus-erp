namespace CodeBus.Core.Domain;

/// <summary>
/// تنبيه للمالك على حركة حساسة (أمر المالك ٢٧ ديسمبر، الفكرة ٢): خصم كبير · تعديل أجرة ·
/// إلغاء بعد الطباعة · فتح خزنة. القناة داخل البرنامج (جرس إشعارات) ولا إرسال خارجي.
/// </summary>
public class OwnerAlert
{
    public int Id { get; set; }
    public DateTime AtUtc { get; set; }
    /// <summary>discount · fare · cancel · safe</summary>
    public string Kind { get; set; } = "discount";
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? RefType { get; set; }
    public string? RefId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public bool IsRead { get; set; }
}
