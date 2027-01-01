namespace CodeBus.Core.Domain;

/// <summary>
/// عقد نقل شركات (أمر المالك ٢٥ ديسمبر): شركة لها سعر متفق على الخط (أو كل الخطوط)، وفترة،
/// وحد ائتمان شهري. تذاكر العقد تُحمَّل على حساب الشركة بدل النقد، وتُسوَّى لاحقًا بكشف حساب.
/// </summary>
public class CompanyContract
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string? TaxNumber { get; set; }
    public string? ContactName { get; set; }
    public string? ContactPhone { get; set; }
    /// <summary>خط السير المتفق عليه — فارغ = كل الخطوط.</summary>
    public string? LineName { get; set; }
    public decimal SeatPrice { get; set; }
    /// <summary>حد الائتمان الشهري (صفر = بلا حد).</summary>
    public decimal MonthlyCreditLimit { get; set; }
    public DateTime StartDateUtc { get; set; }
    public DateTime? EndDateUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Note { get; set; }
    public int OfficeId { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>تحميل تذكرة على عقد شركة — سطر دين على الشركة (لا يُحذف؛ يُلغى بقيد عكسي بسبب).</summary>
public class CompanyContractCharge
{
    public int Id { get; set; }
    public int ContractId { get; set; }
    public int TicketId { get; set; }
    public string TicketNumber { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime AtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public string? Note { get; set; }
    public DateTime? ReversedAtUtc { get; set; }
    public string? ReverseReason { get; set; }
}
