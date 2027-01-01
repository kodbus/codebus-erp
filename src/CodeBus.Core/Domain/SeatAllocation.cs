namespace CodeBus.Core.Domain;

/// <summary>
/// إشغال كرسي فعلي. وجود صف هنا يعني أن الكرسي محجوز الآن.
/// قيد فريد على (TripId, SeatNumber) في قاعدة البيانات هو الحكم النهائي ضد الحجز المزدوج،
/// وإلغاء التذكرة يحذف الصف فيُتاح الكرسي من جديد.
/// </summary>
public class SeatAllocation
{
    public int Id { get; set; }
    public int TripId { get; set; }
    public int SeatNumber { get; set; }
    public int TicketId { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// جزء الخط الذي بيع عليه المقعد (أمر المالك ٣٠ ديسمبر): محطة الصعود ومحطة النزول.
    /// الفارغ يعني «الخط كله» — كل تخصيص قديم يبقى كما هو ويقفل الكرسي كاملًا.
    /// </summary>
    public int? FromStationId { get; set; }
    public int? ToStationId { get; set; }
}
