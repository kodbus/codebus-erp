namespace CodeBus.Core.Domain;

/// <summary>اتجاه الشيك: وارد من عميل أو صادر لمورد/جهة.</summary>
public enum ChequeDirection { Incoming = 1, Outgoing = 2 }

/// <summary>حالة الشيك في دورة تحصيله.</summary>
public enum ChequeStatus { Registered = 1, UnderCollection = 2, Collected = 3, Returned = 4, Cancelled = 5 }

/// <summary>
/// شيك وارد أو صادر (البند ٢٦): البنك والرقم والطرف والمبلغ وتاريخ الاستحقاق وحالة التحصيل.
/// **بلا ترحيل محاسبي** في هذه المرحلة: الترحيل عند التحصيل يحتاج تحديد الحساب الذي يقبض فيه
/// (حساب البنك 1020 أم خزنة المكتب) — قرار المالك، ولا يُخترع من عندنا.
/// </summary>
public class Cheque
{
    public int Id { get; set; }
    public ChequeDirection Direction { get; set; } = ChequeDirection.Incoming;
    public int? BankId { get; set; }
    public string BankName { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    /// <summary>الطرف: العميل في الوارد، المورد/الجهة في الصادر.</summary>
    public string Party { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime DueDate { get; set; }
    public ChequeStatus Status { get; set; } = ChequeStatus.Registered;
    public DateTime? CollectedAtUtc { get; set; }
    /// <summary>الخزنة التي قُبض/صُرف فيها المبلغ عند التحصيل.</summary>
    public int? CashBoxId { get; set; }
    /// <summary>حركة الخزينة الناتجة عن التحصيل (وقيدها يُرحَّل تلقائيًا معها).</summary>
    public int? TreasuryTransactionId { get; set; }
    public int? OfficeId { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static string StatusName(ChequeStatus s) => s switch
    {
        ChequeStatus.Registered => "مسجَّل",
        ChequeStatus.UnderCollection => "تحت التحصيل",
        ChequeStatus.Collected => "محصَّل",
        ChequeStatus.Returned => "مرتجع",
        ChequeStatus.Cancelled => "ملغى",
        _ => "—"
    };

    public static string DirectionName(ChequeDirection d) => d == ChequeDirection.Incoming ? "وارد" : "صادر";
}
