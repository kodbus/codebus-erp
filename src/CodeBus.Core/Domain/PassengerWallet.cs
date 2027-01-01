namespace CodeBus.Core.Domain;

/// <summary>
/// محفظة رصيد الراكب (طلب المالك ٢٦ ديسمبر): رصيد يُشحن ويُخصم منه عند الحجز.
/// لا يُخزَّن الرصيد كرقم يُحدَّث — يُحسب دائمًا من حركاته المعتمدة، فمصدر الحقيقة واحد.
/// </summary>
public class PassengerWallet
{
    public int Id { get; set; }
    /// <summary>رقم الهاتف المطبَّع (أرقام فقط) — مفتاح الراكب في البرنامج.</summary>
    public string Phone { get; set; } = string.Empty;
    public string PassengerName { get; set; } = string.Empty;
    public int? CustomerId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum WalletDirection { Credit = 1, Debit = 2 }

public enum WalletMethod { Cash = 1, InstaPay = 2, EWallet = 3, Balance = 4, Adjustment = 5 }

public enum WalletStatus { Pending = 1, Approved = 2, Rejected = 3 }

/// <summary>حركة محفظة واحدة: شحن أو خصم، بطريقتها وحالتها ومن أنشأها ومن اعتمدها.</summary>
public class WalletTransaction
{
    public int Id { get; set; }
    public int WalletId { get; set; }
    public WalletDirection Direction { get; set; }
    public WalletMethod Method { get; set; }
    public WalletStatus Status { get; set; }
    public decimal Amount { get; set; }
    /// <summary>رقم العملية للتحويل (إنستاباي/محفظة) — إلزامي في الشحن غير النقدي.</summary>
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public int? TicketId { get; set; }
    public int OfficeId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public int? DecidedByUserId { get; set; }
    public string? DecisionNote { get; set; }
}
