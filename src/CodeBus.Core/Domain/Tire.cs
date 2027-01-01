namespace CodeBus.Core.Domain;

/// <summary>
/// سجل إطار بإطار (بندا المالك ٧–٨ من منظومة الصيانة): رقم الإطار، موضعه، تاريخ التركيب،
/// الكيلومتر عند التركيب، عمق النقشة — ومنه تنبيه العمر بالكيلومتر وتدوير الإطارات
/// وتقرير استهلاك إطارات كل حافلة. الإزالة تُسجَّل بالتاريخ والكيلومتر، ولا يُحذف سجل.
/// </summary>
public class Tire
{
    public int Id { get; set; }
    public int BusId { get; set; }
    public int OfficeId { get; set; }
    /// <summary>رقم/سيريال الإطار كما هو مكتوب عليه.</summary>
    public string SerialNumber { get; set; } = string.Empty;
    /// <summary>الموضع: أمامي يمين … إلخ من TirePositions.All.</summary>
    public string Position { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public string? Size { get; set; }
    public DateTime InstalledAtUtc { get; set; }
    public int InstalledKm { get; set; }
    /// <summary>عمق النقشة بالمليمتر عند آخر قياس.</summary>
    public decimal? TreadDepthMm { get; set; }
    public DateTime? TreadCheckedAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? RemovedAtUtc { get; set; }
    public int? RemovedKm { get; set; }
    public string? RemovedReason { get; set; }
    public string? Note { get; set; }
    /// <summary>سعر شراء الإطار (اختياري) — أساس حساب تكلفة الكيلومتر لكل ماركة (الدفعة أ).</summary>
    public decimal? PurchasePrice { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
}

/// <summary>مواضع الإطارات الثابتة.</summary>
public static class TirePositions
{
    public static readonly string[] All =
    {
        "أمامي يمين", "أمامي يسار", "خلفي يمين خارجي", "خلفي يمين داخلي",
        "خلفي يسار خارجي", "خلفي يسار داخلي", "احتياطي"
    };

    public static bool IsKnown(string? p) => p is not null && All.Contains(p);
}
