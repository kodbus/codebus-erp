namespace CodeBus.Core.Domain;

/// <summary>إشعار لمستخدم بعينه (تحويل عهدة أو خزينة، إشعار استلام) — يُقرأ ويُعلَّم مقروءًا.</summary>
public class UserNotification
{
    public int Id { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public int UserId { get; set; }
    public string Kind { get; set; } = "transfer";
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? RefType { get; set; }
    public string? RefId { get; set; }
    public DateTime? ReadAtUtc { get; set; }
}
