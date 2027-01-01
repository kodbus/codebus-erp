namespace CodeBus.Core.Domain;

/// <summary>
/// تحصيل من موظف: ما استلمه المكتب من موظف عن تذاكر رحلة أو مبالغ شحن.
/// يُسجَّل بحركة خزينة «داخل» بنفس المبلغ، ويُخصم من المستحق على الموظف في حساب الرحلة.
/// </summary>
public class EmployeeRemittance
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int OfficeId { get; set; }
    public int UserId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "نقدي";
    /// <summary>"t" لتذاكر الرحلة، و"ship" لمبالغ الشحن.</summary>
    public string Kind { get; set; } = "t";
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }
    public int TreasuryTransactionId { get; set; }
}
