namespace CodeBus.Core.Domain;

/// <summary>
/// فريق موظفين تحت مدير (البند ٥٣): تجميع إداري فقط، لا يمسّ الرواتب ولا الصلاحيات.
/// </summary>
public class Team
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>الموظف المدير للفريق (اختياري).</summary>
    public int? ManagerEmployeeId { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public int? OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
}
