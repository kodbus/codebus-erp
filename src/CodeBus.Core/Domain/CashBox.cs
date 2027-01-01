namespace CodeBus.Core.Domain;

/// <summary>
/// خزنة داخل مكتب (طلب المالك ٢٤ ديسمبر): «خزنة وردية صباحية»، «خزنة مسائية»، «خزنة مدير».
/// الاسم حر، والرصيد الافتتاحي يُسجَّل مرة واحدة، وربطها بحساب من دليل الحسابات اختياري.
/// لا تُحذف خزنة لها حركة — تُعطَّل فقط.
/// </summary>
public class CashBox
{
    public int Id { get; set; }
    public int OfficeId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>الرصيد الافتتاحي للخزنة (لا يدخل في حركات الخزينة، يُضاف إلى الرصيد المحسوب).</summary>
    public decimal OpeningBalance { get; set; }

    /// <summary>حساب من دليل الحسابات (اختياري). فارغ = حساب نقدية المكتب 1010-رقم المكتب.</summary>
    public string? AccountCode { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}
