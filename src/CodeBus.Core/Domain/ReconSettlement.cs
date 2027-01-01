namespace CodeBus.Core.Domain;

/// <summary>
/// طلب تسوية معتمدة لفرق مطابقة (قرار المالك ٢٥ ديسمبر): يُذكر السبب والمبلغ والحسابان،
/// ولا يُرحَّل أي قيد إلا بموافقة المالك. الفرق يبقى ظاهرًا في تقرير المطابقة حتى تُعتمد التسوية.
/// </summary>
public class ReconSettlement
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;

    /// <summary>المبلغ الموجب دائمًا؛ الاتجاه يحدده الحسابان.</summary>
    public decimal Amount { get; set; }

    /// <summary>الحساب المدين (عادةً خزينة المكتب 1010-XX عند نقص الدفتر).</summary>
    public string DebitAccount { get; set; } = "1010";

    /// <summary>الحساب الدائن المقابل من الدليل القائم — لا يُنشأ حساب جديد.</summary>
    public string CreditAccount { get; set; } = "3020";

    public string Reason { get; set; } = string.Empty;

    /// <summary>pending / approved / rejected.</summary>
    public string Status { get; set; } = "pending";
    public string Reference { get; set; } = string.Empty;

    public int RequestedByUserId { get; set; }
    public string RequestedByName { get; set; } = string.Empty;
    public DateTime RequestedAtUtc { get; set; }

    public int? DecidedByUserId { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>القيد الذي أُنشئ عند الاعتماد — لا وجود له قبل الموافقة.</summary>
    public int? JournalEntryId { get; set; }
}
