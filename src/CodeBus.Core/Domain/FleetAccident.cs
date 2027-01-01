namespace CodeBus.Core.Domain;

/// <summary>حالة مستند الحادث.</summary>
public enum AccidentStatus { Open = 1, Closed = 2 }

/// <summary>الطرف المسؤول عن الحادث.</summary>
public enum AccidentFault { Unknown = 0, OurDriver = 1, OtherParty = 2 }

/// <summary>
/// حادث مركبة وتعويضه (البند ٢٣ في قائمة الفجوات): مستند لكل حادث — المركبة والسائق والوقت والمكان،
/// الطرف المسؤول، محضر الشرطة، قيمة الأضرار، والتعويض المستحق لنا والمسدَّد منه.
/// **الترحيل المحاسبي**: قيمة الأضرار تُسجَّل مصروفًا على خزينة مكتب المركبة بزر صريح (مرة واحدة).
/// تعويض الطرف الآخر لنا يُحفظ كمبلغ في المستند فقط، ولا يُرحَّل إيرادًا حتى يحدد المالك أساس المحاسبة.
/// </summary>
public class FleetAccident
{
    public int Id { get; set; }
    /// <summary>رقم المستند: AC-yyyyMMdd-XXXX.</summary>
    public string Number { get; set; } = string.Empty;
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    public int? DriverId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? Location { get; set; }
    public string Description { get; set; } = string.Empty;
    /// <summary>بيان الطرف الآخر (اسم/سيارة/رقم) كما يُكتب في المحضر.</summary>
    public string? OtherParty { get; set; }
    public string? PoliceReportNo { get; set; }
    public AccidentFault Fault { get; set; } = AccidentFault.Unknown;
    /// <summary>قيمة الأضرار بالمركبة.</summary>
    public decimal DamageCost { get; set; }
    /// <summary>تعويض مستحق لنا من الطرف الآخر.</summary>
    public decimal CompensationDue { get; set; }
    /// <summary>ما تم تحصيله من التعويض.</summary>
    public decimal CompensationPaid { get; set; }
    public AccidentStatus Status { get; set; } = AccidentStatus.Open;
    /// <summary>مصروف الأضرار بعد ترحيله (مرة واحدة).</summary>
    public int? ExpenseId { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public int? ClosedByUserId { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int CreatedByUserId { get; set; }

    public static readonly string[] FaultNames = { "غير محدد", "سائقنا", "الطرف الآخر" };
    public static string FaultName(AccidentFault f) => FaultNames[(int)f is >= 0 and <= 2 ? (int)f : 0];
}
