namespace CodeBus.Core.Domain;

/// <summary>
/// تاريخ حالات الشحنة (البند ١٢ — أمر المالك ٣٠ ديسمبر): كل تغيير حالة يُسجَّل صفًّا — الحالة، ووقتها،
/// ومَن غيّرها، وملاحظتها. لا يُعدَّل صفّ ولا يُحذف: السجلّ تراكمي، والحالة الحالية تُقرأ من الشحنة نفسها.
/// </summary>
public class ShipmentStatusLog
{
    public int Id { get; set; }
    public int ShipmentId { get; set; }
    /// <summary>رمز الحالة كما في Shipment.Status (registered · loaded · arrived · delivered · returned · problem).</summary>
    public string Status { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; }
    /// <summary>اسم من غيّر الحالة كما يظهر في سجل التدقيق.</summary>
    public string ByUser { get; set; } = string.Empty;
    public string? Note { get; set; }
}
