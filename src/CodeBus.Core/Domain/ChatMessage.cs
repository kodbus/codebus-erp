namespace CodeBus.Core.Domain;

/// <summary>
/// الدردشة العامة (طلب المالك ٢٨ ديسمبر): غرفة واحدة يراها كل من يدخل بحساب مكتب أو مدير.
/// الحذف لا يمحو الأثر: الصف يبقى بعلامة «حُذفت» مع من حذفها ومتى، ويُسجَّل في سجل التغييرات.
/// </summary>
public class ChatMessage
{
    public int Id { get; set; }
    /// <summary>مفتاح الغرفة — «general» الآن، والبنية تسمح بغرف أخرى بلا تغيير.</summary>
    public string RoomKey { get; set; } = "general";
    public int AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public int? OfficeId { get; set; }
    public string? OfficeName { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; }
    /// <summary>وقت الحذف — NULL يعني رسالة قائمة.</summary>
    public DateTime? DeletedAtUtc { get; set; }
    public int? DeletedByUserId { get; set; }
    public string? DeletedByName { get; set; }

    public bool IsDeleted => DeletedAtUtc is not null;
}

/// <summary>آخر رسالة قرأها المستخدم في الغرفة — أساس عدّاد «غير مقروء» وعلامة «جديد».</summary>
public class ChatReadState
{
    public int Id { get; set; }
    public string RoomKey { get; set; } = "general";
    public int UserId { get; set; }
    public int LastReadMessageId { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
