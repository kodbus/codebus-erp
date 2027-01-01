using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تقرير الموظفين: التذاكر الملغاة تُحصى ولا تُجمع، والمسلَّم يُخصم من المستحق.</summary>
public class StaffReportTests
{
    [Fact(DisplayName = "تقرير الموظفين: المستحق والملغاة والمسلَّم والرصيد")]
    public void Build_CountsLiveOnly_AndSubtractsRemittances()
    {
        var tickets = new List<Ticket>
        {
            new() { Id = 1, IssuedByUserId = 7, Price = 370m, PaidAmount = 370m, Status = TicketStatus.Issued },
            new() { Id = 2, IssuedByUserId = 7, Price = 370m, PaidAmount = 200m, Status = TicketStatus.Issued },
            new() { Id = 3, IssuedByUserId = 7, Price = 370m, PaidAmount = 370m, Status = TicketStatus.Cancelled },
            new() { Id = 4, IssuedByUserId = 9, Price = 500m, PaidAmount = 500m, Status = TicketStatus.Issued }
        };
        var remits = new List<EmployeeRemittance>
        {
            new() { UserId = 7, Amount = 400m, Kind = "t" },
            new() { UserId = 7, Amount = 999m, Kind = "ship" }
        };

        var rows = StaffReportBuilder.Build(tickets, remits, id => id == 7 ? "موظف أ" : "موظف ب");

        var a = rows.Single(r => r.Name == "موظف أ");
        Assert.Equal(2, a.Tickets);
        Assert.Equal(1, a.Cancelled);
        Assert.Equal(740m, a.Due);
        Assert.Equal(570m, a.Collected);
        Assert.Equal(400m, a.Remitted);
        Assert.Equal(340m, a.Balance);

        var b = rows.Single(r => r.Name == "موظف ب");
        Assert.Equal(0m, b.Remitted);
        Assert.Equal(500m, b.Balance);
    }
}
