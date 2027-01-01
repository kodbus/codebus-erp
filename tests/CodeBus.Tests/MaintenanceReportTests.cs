using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تقرير الصيانة لكل حافلة ولكل نوع عطل: العدّ والحالات والتكاليف من التذاكر نفسها.</summary>
public class MaintenanceReportTests
{
    private static MaintenanceTicket T(int busId, string fault, MaintenanceTicketStatus st, decimal parts, decimal labor, decimal docs = 0m)
        => new()
        {
            BusId = busId, FaultType = fault, Status = st,
            PartsCost = parts, LaborCost = labor, DocsCost = docs,
            OpenedAtUtc = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc)
        };

    [Fact(DisplayName = "تقرير الصيانة: يجمع لكل حافلة ولكل نوع عطل ويحسب الإجمالي")]
    public void Groups_by_bus_and_by_fault_type()
    {
        var tickets = new[]
        {
            T(1, "فرامل", MaintenanceTicketStatus.Closed, 240m, 100m),
            T(1, "إطارات", MaintenanceTicketStatus.Open, 0m, 50m),
            T(2, "فرامل", MaintenanceTicketStatus.InProgress, 120m, 0m, 30m)
        };
        var names = new Dictionary<int, string> { [1] = "101", [2] = "736" };

        var rep = MaintenanceReportService.Build(tickets, names);

        Assert.Equal(3, rep.Tickets);
        Assert.Equal(1, rep.Open);
        Assert.Equal(1, rep.InProgress);
        Assert.Equal(1, rep.Closed);
        Assert.Equal(360m, rep.PartsCost);
        Assert.Equal(150m, rep.LaborCost);
        Assert.Equal(30m, rep.DocsCost);
        Assert.Equal(540m, rep.Total);

        var bus1 = rep.ByBus.Single(r => r.Name == "101");
        Assert.Equal(2, bus1.Tickets);
        Assert.Equal(240m, bus1.PartsCost);
        Assert.Equal(390m, bus1.Total);

        var brakes = rep.ByFaultType.Single(r => r.Name == "فرامل");
        Assert.Equal(2, brakes.Tickets);
        Assert.Equal(360m, brakes.PartsCost);
        Assert.Equal(100m, brakes.LaborCost);
    }

    [Fact(DisplayName = "تقرير الصيانة: حافلة بلا اسم معروف تظهر برقمها ولا تختفي من التقرير")]
    public void Unknown_bus_still_appears()
    {
        var rep = MaintenanceReportService.Build(new[] { T(99, "عام", MaintenanceTicketStatus.Open, 0m, 0m) }, new Dictionary<int, string>());
        Assert.Single(rep.ByBus);
        Assert.Equal("حافلة #99", rep.ByBus[0].Name);
    }

    [Fact(DisplayName = "تقرير الصيانة: بلا تذاكر يخرج أصفارًا بلا أخطاء")]
    public void Empty_report_is_zeroed()
    {
        var rep = MaintenanceReportService.Build(Array.Empty<MaintenanceTicket>(), new Dictionary<int, string>());
        Assert.Equal(0, rep.Tickets);
        Assert.Empty(rep.ByBus);
        Assert.Empty(rep.ByFaultType);
        Assert.Equal(0m, rep.Total);
    }
}
