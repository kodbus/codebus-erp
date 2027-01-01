namespace CodeBus.Core.Domain;

/// <summary>البند ٥٥: يوم عطلة رسمي أو خاص بالشركة — تعتمد عليه قواعد الجزاءات والحضور.</summary>
public class Holiday
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>تاريخ العطلة (يوم فقط، بلا وقت).</summary>
    public DateTime Date { get; set; }
    /// <summary>رسمية (حكومة) أو شركة.</summary>
    public string Kind { get; set; } = "رسمية";
    /// <summary>مدفوعة الأجر أم لا.</summary>
    public bool IsPaid { get; set; } = true;
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}
