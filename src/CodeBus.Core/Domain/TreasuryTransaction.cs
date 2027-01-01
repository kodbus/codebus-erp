namespace CodeBus.Core.Domain;

/// <summary>حركة خزينة. رصيد الخزينة = مجموع الداخل ناقص مجموع الخارج.</summary>
public class TreasuryTransaction
{
    public int Id { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public LedgerDirection Direction { get; set; }
    public decimal Amount { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int? TripId { get; set; }
    public int? TicketId { get; set; }
    public int UserId { get; set; }
    public string ReferenceNumber { get; set; } = string.Empty;
    public int? OfficeId { get; set; }

    /// <summary>الخزنة التي دخلها أو خرج منها المال (طلب المالك ٢٤ ديسمبر). فارغ في الحركات القديمة = خزنة المكتب.</summary>
    public int? CashBoxId { get; set; }

    /// <summary>
    /// طريقة القبض/الدفع: cash / wallet / insta / sub. فارغ في الحركات القديمة (تُعامَل نقدًا).
    /// يحدّد حساب الطرف في القيد: المحفظة الإلكترونية لها حساب مستقل 1011 (طلب المالك ٢٤ ديسمبر).
    /// </summary>
    public string? Method { get; set; }

    /// <summary>إن كانت هذه الحركة قيدًا عكسيًا، هذا رقم الحركة الأصلية التي تُلغيها.</summary>
    public int? ReversalOfTransactionId { get; set; }

    /// <summary>وقت الإلغاء بقيد عكسي. null يعني حركة سارية.</summary>
    public DateTime? ReversedAtUtc { get; set; }

    /// <summary>سبب الإلغاء المكتوب، محفوظ مع الحركة نفسها.</summary>
    public string? ReversalReason { get; set; }

    /// <summary>طلب المالك ٢٦ ديسمبر (البند ١١): مسار صورة أو توقيع إثبات تسليم النقدية.</summary>
    public string? ProofPath { get; set; }

    /// <summary>
    /// الحائز الفعلي للنقدية (طلب المالك ٢٤ ديسمبر): الموظف الذي بيده المبلغ.
    /// لا رصيد مخزَّن — الرصيد يُحسب من الصفوف. الصفوف القديمة تأخذ empId = by (UserId).
    /// </summary>
    public int? EmployeeId { get; set; }

    /// <summary>رقم إثبات التسليم: يربط صفّي مستند «تسليم نقدية» (خارج من الموظف + داخل للفرع).</summary>
    public string? TransferId { get; set; }
}
