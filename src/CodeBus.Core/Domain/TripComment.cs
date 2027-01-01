namespace CodeBus.Core.Domain;

/// <summary>
/// تعليق على رحلة (أمر المالك ٢٩ ديسمبر): يكتبه المدير والمحاسب وكل مكتب، ويظهر بالاسم والمكتب والوقت.
/// لا يمحو الحذف الأثر: الصف يبقى بعلامة «حُدفت» مع من حذفها ومتى.
/// </summary>
public class TripComment
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public int? OfficeId { get; set; }
    public string? OfficeName { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public int? DeletedByUserId { get; set; }
    public string? DeletedByName { get; set; }

    public bool IsDeleted => DeletedAtUtc is not null;
}
