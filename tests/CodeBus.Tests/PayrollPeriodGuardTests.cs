using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>حماية شهر المرتبات: أي قيمة غريبة من الرابط تُرَدّ إلى الشهر الحالي بدل إسقاط الشاشة.</summary>
public class PayrollPeriodGuardTests
{
    [Theory]
    [InlineData("2026-12", true)]
    [InlineData("2025-01", true)]
    [InlineData("2026-13", false)]
    [InlineData("2026-00", false)]
    [InlineData("2026-1", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validates_period_shape(string? period, bool expected)
        => Assert.Equal(expected, PayrollService.IsValidPeriod(period));

    [Fact]
    public void Falls_back_to_current_period_instead_of_throwing()
    {
        var current = PayrollService.CurrentPeriod();
        Assert.Equal(current, PayrollService.SafePeriod("2026-13"));
        Assert.Equal(current, PayrollService.SafePeriod("لا شيء"));
        Assert.Equal("2026-11", PayrollService.SafePeriod("2026-11"));
    }
}
