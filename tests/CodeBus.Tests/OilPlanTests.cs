using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة هـ (أمر المالك ٢٨ ديسمبر): خطة الزيوت السنوية تُسقط دورة البند على شهور السنة
/// من آخر تنفيذ، والبند بلا دورة زمنية لا يُخترع له تاريخ.
/// </summary>
public class OilPlanTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 5, 0, 0, DateTimeKind.Utc);

    [Fact(DisplayName = "هـ: بند زيت كل ٩٠ يومًا يعطي ٤ استحقاقات في السنة ويظهر على الشهور")]
    public void Projects_Across_Months()
    {
        var plans = new[]
        {
            new PreventivePlan { Id = 1, BusId = 7, ItemType = "زيت", DaysInterval = 90, LastDoneAtUtc = new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc), IsActive = true }
        };
        var names = new Dictionary<int, string> { [7] = "٧٠٠" };
        var rows = OilPlan.Rows(plans, names, 2027, Now);
        var row = Assert.Single(rows);
        Assert.True(row.HasTimeInterval);
        Assert.Equal(4, row.Occurrences);                       // نُفّذ ٥ يناير ⇒ الاستحقاق ٥ أبريل ثم ٤ يوليو ثم ٢ أكتوبر ثم ٣١ ديسمبر
        var entries = OilPlan.Entries(plans, names, 2027, Now);
        Assert.Equal(4, entries.Count);
        Assert.Equal(new[] { 4, 7, 10, 12 }, entries.Select(e => e.DueDateUtc.Month).ToArray());
        Assert.All(entries, e => Assert.False(e.Overdue));
    }

    [Fact(DisplayName = "هـ: بند زيت بالكيلومترات فقط لا يُخترع له تاريخ")]
    public void KmOnly_Plan_Has_No_Dates()
    {
        var plans = new[]
        {
            new PreventivePlan { Id = 2, BusId = 8, ItemType = "زيت", KmInterval = 5000, DaysInterval = 0, IsActive = true }
        };
        var rows = OilPlan.Rows(plans, new Dictionary<int, string> { [8] = "٨٠٠" }, 2027, Now);
        var row = Assert.Single(rows);
        Assert.False(row.HasTimeInterval);
        Assert.Null(row.FirstDueUtc);
        Assert.Equal(0, row.Occurrences);
        Assert.Empty(OilPlan.Entries(plans, new Dictionary<int, string> { [8] = "٨٠٠" }, 2027, Now));
    }

    [Fact(DisplayName = "هـ: البنود غير الزيتية لا تدخل خطة الزيوت")]
    public void Non_Oil_Excluded()
    {
        var plans = new[]
        {
            new PreventivePlan { Id = 3, BusId = 9, ItemType = "إطارات", DaysInterval = 30, IsActive = true },
            new PreventivePlan { Id = 4, BusId = 9, ItemType = "فلتر زيت", DaysInterval = 60, IsActive = true }
        };
        var rows = OilPlan.Rows(plans, new Dictionary<int, string> { [9] = "٩٠٠" }, 2027, Now);
        var row = Assert.Single(rows);
        Assert.Equal("فلتر زيت", row.ItemType);
    }
}
