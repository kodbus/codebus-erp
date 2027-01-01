using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

public class MaintenanceKmTests
{
    [Fact]
    public void Warns_before_the_due_point_not_after()
    {
        // الحد ٥٠٠٠، مشى ٤٦٠٠ ⇒ باقٍ ٤٠٠ وهو أقل من التحذير (٥٠٠) ⇒ «قادمة» لا «مستحقة».
        var r = MaintenanceKm.Evaluate(4600, 0, 5000);
        Assert.Equal(MaintenanceKm.State.DueSoon, r.State);
        Assert.Equal(400, r.LeftKm);
        Assert.False(r.State == MaintenanceKm.State.Overdue);
    }

    [Fact]
    public void Marks_overdue_when_limit_is_reached()
    {
        var r = MaintenanceKm.Evaluate(5200, 100, 5000);
        Assert.Equal(MaintenanceKm.State.Overdue, r.State);
        Assert.Equal(5100, r.SinceKm);
    }

    [Fact]
    public void Quiet_while_far_from_due()
    {
        var r = MaintenanceKm.Evaluate(2000, 0, 5000);
        Assert.Equal(MaintenanceKm.State.Ok, r.State);
    }

    [Fact]
    public void Unknown_without_odometer()
    {
        Assert.Equal(MaintenanceKm.State.Unknown, MaintenanceKm.Evaluate(null, 0, 5000).State);
    }
}
