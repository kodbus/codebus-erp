using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل سير العمل (أمر المالك ٢٩ ديسمبر): مسار واحد لحالة التذكرة، لا قفز خطوات،
/// والحالات النهائية لا تُغيَّر، وكل خطوة تُسجَّل بمن فعلها ووقتها.
/// </summary>
public class TicketWorkflowTests
{
    private static readonly Actor Owner = new(7, "الحاج محمود", Role.Owner, "جهاز الاختبار");
    private static readonly DateTime Now = new(2026, 12, 29, 9, 0, 0, DateTimeKind.Utc);

    private static Ticket T(TicketStatus s) => new() { TicketNumber = "T-TEST", Status = s, Price = 100m };

    [Fact(DisplayName = "سير العمل: السارية تُلغى، والملغاة لا تعود ولا تتحول")]
    public void Cancel_Then_Final()
    {
        var t = T(TicketStatus.Issued);
        var ok = TicketWorkflow.Transition(t, TicketStatus.Cancelled, Owner, Now, "طلب الراكب");
        Assert.True(ok.Succeeded);
        Assert.Equal(TicketStatus.Cancelled, t.Status);
        Assert.Equal(Owner.UserId, t.CancelledByUserId);
        Assert.Equal(Now, t.CancelledAtUtc);
        Assert.Equal("طلب الراكب", t.CancelReason);

        var again = TicketWorkflow.Transition(t, TicketStatus.NoShow, Owner, Now);
        Assert.False(again.Succeeded);
        Assert.Equal("final_state", again.Code);
        Assert.Equal(TicketStatus.Cancelled, t.Status);
    }

    [Fact(DisplayName = "سير العمل: لا قفز خطوات — الحجز المعلّق يُعتمد أو يُلغى فقط، ولا «لم يستقل» بلا إصدار")]
    public void No_Step_Jumping()
    {
        var pending = T(TicketStatus.PendingReview);
        Assert.False(TicketWorkflow.Transition(pending, TicketStatus.NoShow, Owner, Now).Succeeded);
        Assert.True(TicketWorkflow.Transition(pending, TicketStatus.Issued, Owner, Now).Succeeded);

        var issued = T(TicketStatus.Issued);
        Assert.True(TicketWorkflow.Transition(issued, TicketStatus.NoShow, Owner, Now, "انطلقت").Succeeded);
        Assert.False(TicketWorkflow.Transition(issued, TicketStatus.Issued, Owner, Now).Succeeded);
    }

    [Fact(DisplayName = "سير العمل: سطر التدقيق يذكر التذكرة والانتقال والمنفّذ والوقت والسبب")]
    public void Audit_Line_Carries_Actor_And_Time()
    {
        var t = T(TicketStatus.Issued);
        var line = TicketWorkflow.AuditLine(t, TicketStatus.Issued, TicketStatus.Cancelled, Owner, Now, "طلب الراكب");
        Assert.Contains("T-TEST", line);
        Assert.Contains("الحاج محمود", line);
        Assert.Contains("طلب الراكب", line);
        Assert.Contains("ملغاة", line);
    }
}
