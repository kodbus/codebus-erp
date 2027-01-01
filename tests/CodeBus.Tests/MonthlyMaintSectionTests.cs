using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل الدفعة د (البند ٦ — أمر المالك ٢٨ ديسمبر): التقرير الشهري للمالك فيه قسم صيانة
/// بأرقام الشهر نفسها: تذاكر ومفتوحها ومغلقها وتكاليفها والحافلات وأكثر عطل.
/// </summary>
public class MonthlyMaintSectionTests
{
    [Fact(DisplayName = "د: قسم الصيانة يجمع الأجرة والقطع والمصاريف ويسمّي أكثر عطل")]
    public void Summarizes_Month()
    {
        var tickets = new List<MaintenanceTicket>
        {
            new() { Id = 1, BusId = 5, FaultType = "فرامل", LaborCost = 200m, PartsCost = 300m, Status = MaintenanceTicketStatus.Closed },
            new() { Id = 2, BusId = 5, FaultType = "فرامل", LaborCost = 100m, Status = MaintenanceTicketStatus.Open },
            new() { Id = 3, BusId = 7, FaultType = "تكييف", DocsCost = 150m, Status = MaintenanceTicketStatus.InProgress }
        };
        var r = MaintenanceMonthSummary.Build(tickets);
        Assert.Equal(3, r.Tickets);
        Assert.Equal(2, r.Open);
        Assert.Equal(1, r.Closed);
        Assert.Equal(300m, r.Labor);
        Assert.Equal(300m, r.Parts);
        Assert.Equal(150m, r.Docs);
        Assert.Equal(750m, r.Total);
        Assert.Equal(2, r.Buses);
        Assert.Equal("فرامل (2)", r.TopFault);
    }

    [Fact(DisplayName = "د: شهر بلا تذاكر يعطي أصفارًا لا فراغًا")]
    public void Empty_Month()
    {
        var r = MaintenanceMonthSummary.Build(Array.Empty<MaintenanceTicket>());
        Assert.Equal(0, r.Tickets);
        Assert.Equal(0m, r.Total);
        Assert.Equal("—", r.TopFault);
    }
}
