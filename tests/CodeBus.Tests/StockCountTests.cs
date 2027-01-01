using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة هـ (أمر المالك ٢٨ ديسمبر): الجرد بالباركود يقارن المعدود بالنظام،
/// ويعطي الفرق وقيمته بالمال — ولا يعدّل رصيدًا ولا يخترع صنفًا غير موجود.
/// </summary>
public class StockCountTests
{
    private static Part P(int id, string name, int qty, decimal price, string? bar = null)
        => new() { Id = id, Name = name, Quantity = qty, UnitPrice = price, Barcode = bar, IsActive = true };

    [Fact(DisplayName = "هـ: الجرد يعطي الفرق وقيمته والإجمالي")]
    public void Compare_Counted_With_System()
    {
        var parts = new[] { P(1, "فلتر زيت", 10, 120m, "A1"), P(2, "طرمبة", 2, 500m, "B2"), P(3, "حزام", 5, 80m, "C3") };
        var counted = new Dictionary<int, int> { [1] = 8, [2] = 4, [3] = 5 };
        var lines = StockCount.Build(parts, counted);

        var f1 = lines.First(l => l.PartId == 1);
        Assert.Equal(-2, f1.Diff);
        Assert.Equal(-240m, f1.DiffValue);
        var f2 = lines.First(l => l.PartId == 2);
        Assert.Equal(2, f2.Diff);
        Assert.Equal(1000m, f2.DiffValue);
        Assert.True(lines.First(l => l.PartId == 3).Match);

        var sum = StockCount.Summarize(lines);
        Assert.Equal(3, sum.Lines);
        Assert.Equal(1, sum.Matched);
        Assert.Equal(1, sum.Short);
        Assert.Equal(1, sum.Surplus);
        Assert.Equal(760m, sum.NetValue);   // -240 + 1000
    }

    [Fact(DisplayName = "هـ: ما لم يُعدّ يبقى على رصيد النظام، والأصناف الصفرية غير المعدودة لا تزدحم")]
    public void Uncounted_Stays_At_System_Qty()
    {
        var parts = new[] { P(1, "فلتر", 7, 10m), P(2, "صنف صفري", 0, 5m) };
        var lines = StockCount.Build(parts, new Dictionary<int, int>());
        var only = Assert.Single(lines);
        Assert.Equal(1, only.PartId);
        Assert.Equal(0, only.Diff);
    }
}
