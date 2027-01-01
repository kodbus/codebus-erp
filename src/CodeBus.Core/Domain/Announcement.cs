namespace CodeBus.Core.Domain;

/// <summary>
/// الإعلان الإداري (أمر المالك ٢٩ ديسمبر): يكتبه المالك أو المدير، فيظهر شريطًا أعلى كل شاشة عند كل المكاتب
/// بتاريخه واسم كاتبه، ولا يردّ عليه المكتب، ويبقى ظاهرًا حتى يخفيه المالك.
/// الإخفاء لا يمحو: الصف يبقى بسجل من أخفاه ومتى، وسجل القراءة يبقى كاملًا.
/// </summary>
public class Announcement
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    /// <summary>جمهور الإعلان: all الآن، والبنية تسمح بـsaid/cairo/office:{id} لاحقًا.</summary>
    public string Audience { get; set; } = "all";
    public int AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? HiddenAtUtc { get; set; }
    public int? HiddenByUserId { get; set; }
    public string? HiddenByName { get; set; }

    public bool IsActive => HiddenAtUtc is null;
}

/// <summary>من قرأ الإعلان ومتى — أساس عدّاد «من قرأ ومن لم يقرأ».</summary>
public class AnnouncementRead
{
    public int Id { get; set; }
    public int AnnouncementId { get; set; }
    public int UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public int? OfficeId { get; set; }
    public string? OfficeName { get; set; }
    public DateTime ReadAtUtc { get; set; }
}
