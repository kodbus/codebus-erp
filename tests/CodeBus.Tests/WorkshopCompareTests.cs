using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل مقارنة الورش لنفس نوع العمل (أمر المالك ٢٨ ديسمبر):
/// لا تُقارن ورشة في الفرامل بورشة في الزيت، والأرخص والأسرع يُوسمان داخل النوع نفسه،
/// ومتوسط أيام الإغلاق يُحسب للتذاكر المنجزة وحدها.
/// </summary>
public class WorkshopCompareTests
{
    private static MaintenanceTicket T(string fault, string shop, decimal labor, int openDaysAgo, int? closedAfterDays)
    {
        var opened = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-openDaysAgo);
        return new MaintenanceTicket
        {
            BusId = 1, OfficeId = 1, Number = "W-" + Guid.NewGuid().ToString("N")[..6],
            FaultType = fault, Workshop = shop, LaborCost = labor, Status = MaintenanceTicketStatus.Closed,
            OpenedAtUtc = opened,
            ClosedAtUtc = closedAfterDays is int d ? opened.AddDays(d) : null
        };
    }

    [Fact(DisplayName = "الأرخص والأسرع داخل نفس نوع العطل، ولا مقارنة بين نوعين")]
    public void Cheapest_And_Fastest_Are_Marked_Within_Same_Fault_Type()
    {
        var tickets = new[]
        {
            T("فرامل", "ورشة أ", 100m, 10, 5),   // متوسط 100 · 5 أيام
            T("فرامل", "ورشة ب", 60m, 10, 9),    // الأرخص · 9 أيام
            T("زيت", "ورشة أ", 200m, 10, 2),
            T("زيت", "ورشة ج", 150m, 10, 1)
        };
        var rep = MaintenanceReportService.Build(tickets, new Dictionary<int, string> { [1] = "حافلة 1" });
        var brakes = rep.WorkshopByType.Where(r => r.FaultType == "فرامل").ToList();
        Assert.Equal(2, brakes.Count);
        Assert.True(brakes.Single(r => r.Workshop == "ورشة ب").Cheapest);
        Assert.False(brakes.Single(r => r.Workshop == "ورشة أ").Cheapest);
        Assert.True(brakes.Single(r => r.Workshop == "ورشة أ").Fastest);
        Assert.Equal(5, brakes.Single(r => r.Workshop == "ورشة أ").AvgDays);

        var oil = rep.WorkshopByType.Where(r => r.FaultType == "زيت").ToList();
        Assert.True(oil.Single(r => r.Workshop == "ورشة ج").Cheapest);
        Assert.True(oil.Single(r => r.Workshop == "ورشة ج").Fastest);
    }

    [Fact(DisplayName = "ورشة واحدة لنوع واحد لا تُوسم أرخص ولا أسرع (لا مقارنة بلا منافس)")]
    public void Single_Workshop_Is_Not_Marked()
    {
        var rep = MaintenanceReportService.Build(new[] { T("تكييف", "ورشة وحيدة", 50m, 3, 2) },
            new Dictionary<int, string> { [1] = "حافلة 1" });
        var row = Assert.Single(rep.WorkshopByType);
        Assert.False(row.Cheapest);
        Assert.False(row.Fastest);
    }

    [Fact(DisplayName = "التعادل في المتوسط يوسم كل الورش المتعادلة، و«غير محددة» لا تُوسم أبدًا")]
    public void Ties_Are_All_Marked_And_Unnamed_Is_Never_Marked()
    {
        var tickets = new[]
        {
            T("فرامل", "ورشة أ", 80m, 10, 4),
            T("فرامل", "ورشة ب", 80m, 10, 4),
            T("فرامل", "ورشة ج", 300m, 10, 1),
            new MaintenanceTicket { BusId = 1, OfficeId = 1, Number = "W-NON", FaultType = "فرامل",
                Workshop = null, LaborCost = 0m, Status = MaintenanceTicketStatus.Closed,
                OpenedAtUtc = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc),
                ClosedAtUtc = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc) }
        };
        var rep = MaintenanceReportService.Build(tickets, new Dictionary<int, string> { [1] = "حافلة 1" });
        var rows = rep.WorkshopByType.Where(r => r.FaultType == "فرامل").ToList();
        var unnamed = rows.Single(r => r.Workshop == "غير محددة");
        Assert.False(unnamed.Cheapest);
        Assert.False(unnamed.Fastest);
        Assert.True(rows.Single(r => r.Workshop == "ورشة أ").Cheapest);
        Assert.True(rows.Single(r => r.Workshop == "ورشة ب").Cheapest);
        Assert.False(rows.Single(r => r.Workshop == "ورشة ج").Cheapest);
        Assert.True(rows.Single(r => r.Workshop == "ورشة ج").Fastest);
        Assert.False(rows.Single(r => r.Workshop == "ورشة أ").Fastest);
    }
}
