namespace CodeBus.Core.Domain;

/// <summary>سطر في كشف التأمينات الشهري: الأساسي وحصة الموظف وحصة الشركة لكل موظف.</summary>
public class PayrollInsuranceRow
{
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public decimal BaseSalary { get; set; }
    public decimal EmployeeShare { get; set; }
    public decimal CompanyShare { get; set; }
    public decimal Net { get; set; }
    public string Status { get; set; } = "draft";
    public string Period { get; set; } = string.Empty;
}
