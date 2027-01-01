namespace CodeBus.Core.Domain;

/// <summary>
/// طلب موافقة (طلب صرف أو تسوية عهدة): يبقى معلّقًا بلا أي أثر مالي،
/// ولا يُرحَّل مستنده إلا بعد اكتمال عدد الموافقات المطلوب (١ أو ٣ أو ٥ مستويات).
/// </summary>
public class ApprovalRequest
{
    public int Id { get; set; }

    /// <summary>disbursement = طلب صرف · custody = تسوية عهدة.</summary>
    public string Kind { get; set; } = "disbursement";

    public string Title { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int OfficeId { get; set; }
    public int RequestedByUserId { get; set; }
    public string RequestedByName { get; set; } = string.Empty;
    public DateTime RequestedAtUtc { get; set; }

    /// <summary>pending / approved / rejected / cancelled.</summary>
    public string Status { get; set; } = "pending";

    /// <summary>عدد الموافقات المطلوب: ١ أو ٣ أو ٥.</summary>
    public int RequiredLevels { get; set; } = 1;
    public int ApprovalsCount { get; set; }
    public string? Note { get; set; }
    public string? DecisionNote { get; set; }

    /// <summary>مرجع الطلب كما يظهر في المستندات واليومية.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>حركة الخزينة التي أُنشئت عند اعتماد الطلب — لا وجود لها قبل الاعتماد.</summary>
    public int? TreasuryTransactionId { get; set; }
    public DateTime? PostedAtUtc { get; set; }

    public List<ApprovalStep> Steps { get; set; } = new();
}

/// <summary>خطوة موافقة: كل مستخدم يعتمد مرة واحدة فقط، ولا يعتمد طلبه بنفسه.</summary>
public class ApprovalStep
{
    public int Id { get; set; }
    public int RequestId { get; set; }
    public int Level { get; set; }
    public int ApproverUserId { get; set; }
    public string ApproverName { get; set; } = string.Empty;
    public string Decision { get; set; } = "approved";
    public DateTime DecidedAtUtc { get; set; }
    public string? Note { get; set; }
}
