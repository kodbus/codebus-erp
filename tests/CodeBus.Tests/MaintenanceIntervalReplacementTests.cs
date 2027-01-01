using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة هـ (أمر المالك ٢٨ ديسمبر): كم كيلومتر بين كل صيانة يُحسب من سجل العدادات،
/// واقتراح الحافلة البديلة لا يخرج عن المكتب ولا يقترح حافلة متوقفة أو أصغر من المطلوب.
/// </summary>
public class MaintenanceIntervalReplacementTests
{
    [Fact(DisplayName = "هـ: متوسط الكيلومترات بين الصيانات من العدادات، والعدّاد الراجع يُهمَل")]
    public void Interval_From_Odometer()
    {
        var records = new List<BusMaintenance>
        {
            new() { Id = 1, BusId = 5, Date = new DateTime(2026, 9, 1), OdometerKm = 10000 },
            new() { Id = 2, BusId = 5, Date = new DateTime(2026, 10, 1), OdometerKm = 15000 },
            new() { Id = 3, BusId = 5, Date = new DateTime(2026, 11, 1), OdometerKm = 14000 }, // عدّاد رجع: يُهمَل
            new() { Id = 4, BusId = 5, Date = new DateTime(2026, 12, 1), OdometerKm = 21000 }
        };
        var r = MaintenanceInterval.Compute(records);
        Assert.Equal(4, r.Services);
        Assert.Equal(7000, r.LastKm);   // 14000 ← 21000 (المسافة السالبة أُهملت، لا القراءة)
        Assert.Equal(6000, r.AvgKm);    // (5000 + 7000) ÷ 2
    }

    [Fact(DisplayName = "هـ: أقل من صيانتين بعدّاد ⇒ لا متوسط مخترع")]
    public void Interval_Needs_Two_Points()
    {
        var one = new List<BusMaintenance> { new() { Id = 1, Date = new DateTime(2026, 12, 1), OdometerKm = 9000 } };
        var r = MaintenanceInterval.Compute(one);
        Assert.Equal(1, r.Services);
        Assert.Null(r.AvgKm);
        Assert.Null(r.LastKm);
    }

    [Fact(DisplayName = "هـ: البديل من نفس المكتب فقط، غير متوقف، ومقاعده تكفي")]
    public void Replacement_Suggestions()
    {
        var fleet = new List<Bus>
        {
            new() { Id = 1, Number = "المعطلة", OfficeId = 1, SeatCapacity = 50, IsActive = true },
            new() { Id = 2, Number = "بديل-50", OfficeId = 1, SeatCapacity = 50, IsActive = true },
            new() { Id = 3, Number = "بديل-30", OfficeId = 1, SeatCapacity = 30, IsActive = true },  // أصغر: مرفوض
            new() { Id = 4, Number = "بديل-60", OfficeId = 1, SeatCapacity = 60, IsActive = true },
            new() { Id = 5, Number = "مكتب-آخر", OfficeId = 2, SeatCapacity = 50, IsActive = true }, // مكتب آخر: مرفوض
            new() { Id = 6, Number = "متوقفة", OfficeId = 1, SeatCapacity = 50, IsActive = true },   // متوقفة: مرفوضة
            new() { Id = 7, Number = "معطّلة-سجل", OfficeId = 1, SeatCapacity = 50, IsActive = false } // غير مفعّلة: مرفوضة
        };
        var down = new HashSet<int> { 1, 6 };
        var res = BusReplacement.Suggest(1, 1, 50, fleet, down);
        Assert.Equal(new[] { "بديل-50", "بديل-60" }, res.Select(r => r.BusNumber).ToArray());
    }
}
