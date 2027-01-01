using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// نص مشاركة التذكرة: الحجز المتعدد يذكر كل المقاعد والإجمالي الكامل، وأرقام المقاعد معزولة LTR
/// حتى لا يقرأها العربي معكوسة («4، 3» بدل «3، 4»).
/// </summary>
public class TicketShareLockTests
{
    [Fact(DisplayName = "وقت الحضور في نص التذكرة = التحرك − ٣٠ دقيقة")]
    public void Boarding_Time12_Is_Half_Hour_Earlier()
    {
        var trip = new DateTime(2026, 12, 23, 18, 0, 0, DateTimeKind.Utc); // 8:00 م القاهرة
        Assert.Equal("07:30 م", Fmt.BoardingTime12(null, trip));
        Assert.Equal("08:45 م", Fmt.BoardingTime12("21:15", trip));
        Assert.Equal("11:45 م", Fmt.BoardingTime12("00:15", trip));
    }

    [Fact(DisplayName = "قائمة المقاعد تُعزل LTR في القالب، والنص يذكر المقاعد والإجمالي للحجز المتعدد")]
    public void Seats_Are_Isolated_And_Multi_Seat_Text_Is_Used()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        string R(params string[] p) => File.ReadAllText(Path.GetFullPath(Path.Combine(web, Path.Combine(p))));

        var controller = R("Controllers", "TicketsController.cs");
        Assert.Contains("\\u2066", controller);   // LRI
        Assert.Contains("\\u2069", controller);   // PDI

        var view = R("Views", "Tickets", "View.cshtml");
        Assert.Contains("data-wa-seats", view);
        Assert.Contains("data-wa-count", view);
        Assert.Contains("data-wa-board", view);
        Assert.Contains("الإجمالي: ", view);      // الحجز المتعدد: الإجمالي الكامل
        Assert.Contains("المقاعد: ", view);
    }
}
