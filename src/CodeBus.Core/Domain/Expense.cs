namespace CodeBus.Core.Domain;

/// <summary>
/// مصروف: وقود أو صيانة أو مصروف عام. كل مصروف يُسجَّل بحركة خزينة «خارج» بمبلغه نفسه،
/// فلا يوجد مصروف بلا أثر في الخزينة ولا رصيد مزدوج.
/// </summary>
public class Expense
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string Category { get; set; } = "عام";
    public decimal Amount { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public int? BusId { get; set; }
    /// <summary>السائق الذي يخصّه المصروف (الدفعة ب: أبعاد المصروف على الحافلة والسائق والورشة).</summary>
    public int? DriverId { get; set; }
    /// <summary>الورشة التي يخصّها المصروف (اسم حر كما في تذاكر الصيانة).</summary>
    public string? Workshop { get; set; }
    public int? TripId { get; set; }
    public string? Note { get; set; }
    public string ReferenceNumber { get; set; } = string.Empty;
    public int UserId { get; set; }
    public int TreasuryTransactionId { get; set; }

    /// <summary>وقت إلغاء المصروف بقيد عكسي على حركة خزينته. null يعني مصروفًا ساريًا.</summary>
    public DateTime? ReversedAtUtc { get; set; }

    /// <summary>سبب إلغاء المصروف المكتوب.</summary>
    public string? ReversalReason { get; set; }
}
