namespace CodeBus.Core.Domain;

/// <summary>تعبئة وقود لحافلة: اللترات والتكلفة والعداد، ويُربط برحلة إن كانت التعبئة في الطريق.</summary>
public class FuelLog
{
    public int Id { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    public DateTime Date { get; set; }
    public decimal Litres { get; set; }
    public decimal Cost { get; set; }
    public int? OdometerKm { get; set; }
    public int? TripId { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int UserId { get; set; }

    /// <summary>سعر اللتر محسوبًا من التكلفة واللترات.</summary>
    /// <summary>عمولة بتروآب على هذه التعبئة (تُقيَّد على حساب العمولات).</summary>
    public decimal Commission { get; set; }

    /// <summary>المورد الذي تمّت التعبئة معه (بتروآب) — فارغ يعني نقدًا.</summary>
    public int? SupplierId { get; set; }

    /// <summary>مرجع التعبئة عند المزوّد (يُملأ لاحقًا عند السحب الآلي).</summary>
    public string? ExternalRef { get; set; }

    // ── الإبطال بدل الحذف (قرار المالك): السجل يبقى، ويُستبعد من المجاميع والتقارير ──
    /// <summary>وقت الإبطال (UTC) — NULL = سجل ساري.</summary>
    public DateTime? VoidedAtUtc { get; set; }
    public int? VoidedByUserId { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>ملغى: يظهر في الشاشة مشطوبًا ولا يُحتسب في أي مجموع.</summary>
    public bool IsVoided => VoidedAtUtc is not null;

    public decimal PricePerLitre => Litres > 0 ? Math.Round(Cost / Litres, 2) : 0m;
}
