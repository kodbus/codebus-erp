using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل البنود ١٢–١٤ من منظومة الصيانة (أمر المالك ٢٨ ديسمبر):
/// ١٢ تكلفة الصيانة لكل ١٠٠ كم لكل حافلة، ١٣ مقارنة الورش، ١٤ التقرير الشهري ١٢ شهرًا.
/// حساب فقط من تذاكر الصيانة — لا كتابة ولا تعديل لأي رقم.
/// </summary>
public class MaintenanceCostTests
{
    private static MaintenanceTicket Ticket(int busId, string fault, string? workshop, decimal parts, decimal labor, DateTime openedUtc, MaintenanceTicketStatus st = MaintenanceTicketStatus.Closed)
        => new()
        {
            Id = busId * 100 + (int)(parts + labor), BusId = busId, FaultType = fault, Workshop = workshop,
            PartsCost = parts, LaborCost = labor, OpenedAtUtc = openedUtc, Status = st
        };

    [Fact(DisplayName = "١٢: التكلفة لكل ١٠٠ كم تُحسب من الكيلومترات، وتغيب بلا كيلومترات")]
    public void Per100Km()
    {
        var utc = new DateTime(2026, 12, 10, 6, 0, 0, DateTimeKind.Utc);
        var tickets = new[]
        {
            Ticket(1, "فرامل", "ورشة النور", 700m, 300m, utc),
            Ticket(1, "إطارات", "ورشة النور", 500m, 0m, utc),
            Ticket(2, "زيت", "ورشة الحرية", 200m, 100m, utc)
        };
        var names = new Dictionary<int, string> { [1] = "101", [2] = "102" };
        var km = new Dictionary<int, int> { [1] = 5000 }; // الحافلة ١٠٢ بلا كيلومترات

        var rep = MaintenanceReportService.Build(tickets, names, km);

        var b1 = rep.ByBus.Single(r => r.Name == "101");
        Assert.Equal(5000, b1.Km);
        Assert.Equal(1500m, b1.Total);
        Assert.Equal(30.00m, b1.Per100);            // 1500 / 5000 * 100

        var b2 = rep.ByBus.Single(r => r.Name == "102");
        Assert.Equal(0, b2.Km);
        Assert.Null(b2.Per100);                      // لا رقم مخمَّن بلا كيلومترات
        Assert.Equal(1800m, rep.Total);              // الإجمالي لا يتأثر بغياب الكيلومترات
        Assert.Equal(36.00m, rep.Per100);            // 1800 / 5000 * 100 للأسطول
    }

    [Fact(DisplayName = "١٣: مقارنة الورش — تجميع بالورشة ومتوسط التذكرة و«غير محددة» للتذاكر بلا ورشة")]
    public void WorkshopComparison()
    {
        var utc = new DateTime(2026, 12, 11, 6, 0, 0, DateTimeKind.Utc);
        var tickets = new[]
        {
            Ticket(1, "فرامل", "ورشة النور", 700m, 300m, utc),
            Ticket(2, "فرامل", "ورشة النور", 400m, 100m, utc),
            Ticket(3, "زيت", "  ورشة الحرية  ", 200m, 100m, utc),
            Ticket(4, "كهرباء", null, 50m, 0m, utc)
        };
        var names = new Dictionary<int, string> { [1] = "101", [2] = "102", [3] = "103", [4] = "104" };

        var rep = MaintenanceReportService.Build(tickets, names);

        Assert.Equal(3, rep.ByWorkshop.Count);
        var nour = rep.ByWorkshop.Single(r => r.Name == "ورشة النور");
        Assert.Equal(2, nour.Tickets);
        Assert.Equal(1500m, nour.Total);
        Assert.Equal(750m, nour.Average);
        var horia = rep.ByWorkshop.Single(r => r.Name == "ورشة الحرية"); // مسافات تُقلَّم
        Assert.Equal(300m, horia.Total);
        var none = rep.ByWorkshop.Single(r => r.Name == "غير محددة");
        Assert.Equal(1, none.Tickets);
        Assert.Equal(1500m, rep.ByWorkshop[0].Total); // الأعلى تكلفة أولًا
    }

    [Fact(DisplayName = "١٤: التقرير الشهري — ١٢ شهرًا بالترتيب، الشهر الفارغ صفر، والتصفية بتوقيت القاهرة")]
    public void MonthlyTwelve()
    {
        // ٢٨ ديسمبر ٢٣:٣٠ UTC = ٢٩ ديسمبر بتوقيت القاهرة → يجب أن يُحسب على ديسمبر
        var dec = new DateTime(2026, 12, 28, 23, 30, 0, DateTimeKind.Utc);
        var nov = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);
        var tickets = new[]
        {
            Ticket(1, "فرامل", "ورشة النور", 700m, 300m, dec),
            Ticket(2, "زيت", "ورشة النور", 100m, 0m, nov)
        };

        var rows = MaintenanceReportService.Monthly(tickets, new DateTime(2026, 12, 1), 12,
            d => d.AddHours(2)); // القاهرة = UTC+2

        Assert.Equal(12, rows.Count);
        Assert.Equal("2026-01", rows[0].Month);
        Assert.Equal("2026-12", rows[^1].Month);
        Assert.Equal(1, rows[^1].Tickets);           // تذكرة ديسمبر وحدها (رغم أنها ٢٩ ديسمبر بتوقيت القاهرة)
        Assert.Equal(1000m, rows[^1].Total);
        Assert.Equal(1, rows[^2].Tickets);           // نوفمبر
        Assert.Equal(0, rows[^3].Tickets);           // أكتوبر فارغ لكنه ظاهر
        Assert.Equal(1100m, rows.Sum(r => r.Total)); // لا تذكرة تسقط من التقرير
    }
}
