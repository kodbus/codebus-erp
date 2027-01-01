namespace CodeBus.Core.Domain;

/// <summary>مستند أسطول: رخصة أو تأمين أو فحص لحافلة أو سائق، برقمه وتاريخ انتهائه ورابطه.</summary>
public class FleetDocument
{
    public int Id { get; set; }
    public int OfficeId { get; set; }

    /// <summary>الجهة: "bus" لحافلة أو "driver" لسائق.</summary>
    public string OwnerType { get; set; } = "bus";
    public int OwnerId { get; set; }
    public string Kind { get; set; } = "أخرى";
    public string? Number { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Url { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }

    public static readonly string[] Kinds =
        { "رخصة حافلة", "تأمين حافلة", "فحص فني", "خط سير", "رخصة قيادة", "بطاقة سائق", "تأمين سائق", "أخرى" };
}
