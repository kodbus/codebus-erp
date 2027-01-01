namespace CodeBus.Core.Domain;

/// <summary>
/// تعبئة سوّار كما تصل من بوابة بتروآب: تُحفظ بكل حقولها الأصلية أولًا (بلا تعديل)،
/// ثم تُربط بحافلة عندنا وتُقيَّد مصروفًا. رقم الفاتورة هو مفتاح منع التكرار.
/// </summary>
public class PetroAppFill
{
    public int Id { get; set; }
    /// <summary>رقم الفاتورة عند بتروآب — فريد، والاستيراد مرتين لا يُنشئ سطرين.</summary>
    public string InvoiceNumber { get; set; } = string.Empty;
    public string? Branch { get; set; }
    public string? PlateNumber { get; set; }
    public string? InternalNumber { get; set; }
    public string? TripNumber { get; set; }
    public string? FuelType { get; set; }
    public decimal PricePerLitre { get; set; }
    public decimal Litres { get; set; }
    public decimal Cost { get; set; }
    public decimal? KmPerLitre { get; set; }
    public decimal? ConsumptionPer100 { get; set; }
    public decimal ServiceFee { get; set; }
    public string? DriverName { get; set; }
    public string? MeterImageUrl { get; set; }

    /// <summary>قراءة العدّاد لحظة التعبئة (إن أرسلتها بتروآب) — أساس حساب لتر/١٠٠كم الحقيقي.</summary>
    public int? OdometerKm { get; set; }
    public DateTime AtUtc { get; set; }

    /// <summary>الحافلة التي رُبطت باللوحة — NULL يعني لوحة غير مربوطة تحتاج تدخّل المالك.</summary>
    public int? BusId { get; set; }
    public int? OfficeId { get; set; }
    /// <summary>
    /// استبعاد التعبئة (أمر المالك ٢٩ ديسمبر): «ليست تبع كود باص». تُعلَّم ولا تُحذف،
    /// وتخرج من عدّاد «غير مربوطة» ومن حساب وقود الحافلات والتقارير. التراجع متاح.
    /// </summary>
    public DateTime? ExcludedAtUtc { get; set; }
    public int? ExcludedByUserId { get; set; }
    public string? ExcludedReason { get; set; }

    /// <summary>مستبعدة: لا تُعدّ «غير مربوطة» ولا تدخل حساب وقود.</summary>
    public bool IsExcluded => ExcludedAtUtc is not null;

    /// <summary>سطر التعبئة في البرنامج بعد الترحيل (FuelLog).</summary>
    public int? FuelLogId { get; set; }
    public DateTime ImportedAtUtc { get; set; }
    public string ImportedBy { get; set; } = string.Empty;
    public string? BatchId { get; set; }
}

/// <summary>سجل دفعة استيراد: من دفع، وكم سطرًا قُرئ، وكم جديدًا وكم مكررًا.</summary>
public class PetroAppBatch
{
    public int Id { get; set; }
    public string BatchKey { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public int Read { get; set; }
    public int New { get; set; }
    public int Duplicate { get; set; }
    public int Unmapped { get; set; }
    public string? Note { get; set; }
}
