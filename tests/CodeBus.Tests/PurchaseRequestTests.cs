using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البند ١٥ من منظومة الصيانة (أمر المالك ٢٨ ديسمبر): تنبيه القطعة تحت الحد الأدنى
/// وطلب شراء جاهز بضغطة — الكمية المقترحة والتقدير، بلا شراء ولا تعديل رصيد.
/// </summary>
public class PurchaseRequestTests
{
    private static Part P(int id, string name, int qty, int min, decimal price, string? code = null)
        => new() { Id = id, Name = name, Quantity = qty, MinQuantity = min, UnitPrice = price, Code = code, IsActive = true };

    [Fact(DisplayName = "١٥: يظهر فقط ما عند الحد أو تحته، والكمية المقترحة ترفع الرصيد لضعف الحد")]
    public void LowStockOnly()
    {
        var parts = new[]
        {
            P(1, "فلتر زيت", 2, 5, 120m, "F-1"),   // تحت الحد
            P(2, "طرمبة ماء", 0, 3, 900m),          // نفدت
            P(3, "بوجيهات", 20, 5, 60m),            // فوق الحد — لا تظهر
            P(4, "مساحات", 4, 0, 50m)               // بلا حد أدنى — لا تظهر
        };
        var moves = new[]
        {
            new PartMove { Id = 1, PartId = 1, Quantity = 10, Type = "in", Note = "مؤسسة النور", AtUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc) },
            new PartMove { Id = 2, PartId = 1, Quantity = 8, Type = "out", AtUtc = new DateTime(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc) }
        };

        var req = PurchaseRequestService.Build(parts, moves, new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(2, req.Rows.Count);
        var filter = req.Rows.Single(r => r.Name == "فلتر زيت");
        Assert.Equal(8, filter.Suggested);                 // 5*2 - 2
        Assert.Equal(960m, filter.EstimatedCost);          // 8 * 120
        Assert.Equal("مؤسسة النور", filter.Supplier);      // من آخر توريد
        Assert.Equal("تحت الحد الأدنى", filter.Reason);

        var pump = req.Rows.Single(r => r.Name == "طرمبة ماء");
        Assert.Equal(6, pump.Suggested);                   // 3*2 - 0
        Assert.Equal("نفدت الكمية", pump.Reason);
        Assert.Equal(0, req.Rows[0].Quantity);             // النافد أولًا
        Assert.Equal(6360m, req.EstimatedTotal);           // 960 + (6 × 900) = 6360
    }
}
