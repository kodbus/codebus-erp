namespace CodeBus.Core.Domain;

/// <summary>
/// وثيقة تأمين حافلة بأقساطها (البند ٢١): الشركة ورقم الوثيقة ومدة التغطية والقسط الإجمالي،
/// والأقساط تُولَّد بالتساوي (آخر قسط يأخذ الباقي بالقروش) وتُتابَع بالتاريخ والمبلغ والسداد.
/// </summary>
public class FleetInsurancePolicy
{
    public int Id { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    public string Company { get; set; } = string.Empty;
    public string? PolicyNumber { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal TotalPremium { get; set; }
    public int InstallmentCount { get; set; } = 1;
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }
    public List<FleetInsuranceInstallment> Installments { get; set; } = new();

    public decimal PaidTotal => decimal.Round(Installments.Sum(i => i.PaidAmount ?? 0m), 2);
    public decimal RemainingTotal => decimal.Round(TotalPremium - PaidTotal, 2);
}

/// <summary>قسط تأمين: تاريخ استحقاقه ومبلغه وسداده (يرتبط بمصروف الخزينة عند السداد).</summary>
public class FleetInsuranceInstallment
{
    public int Id { get; set; }
    public int PolicyId { get; set; }
    public int Seq { get; set; }
    public DateTime DueDate { get; set; }
    public decimal Amount { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public decimal? PaidAmount { get; set; }
    public int? ExpenseId { get; set; }
    public int? PaidByUserId { get; set; }
    public string? Note { get; set; }
}
