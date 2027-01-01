namespace CodeBus.Core.Domain;

/// <summary>البند ٥٤: مستند الموظف (عقد، بطاقة، شهادة، تأمين) — سجل بالبيانات وتواريخ الصلاحية.</summary>
public class EmployeeDocument
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    /// <summary>نوع المستند: عقد عمل، بطاقة رقم قومي، شهادة صحية، تأمين، مؤهل، أخرى.</summary>
    public string Kind { get; set; } = "عقد عمل";
    public string Title { get; set; } = string.Empty;
    public string? Number { get; set; }
    public DateTime? IssuedOn { get; set; }
    public DateTime? ExpiresOn { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}
