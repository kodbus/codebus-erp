using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>سقف صرف الخزينة: بلا سقف لا بوابة، والسقف يحوّل الصرف إلى طلب صرف.</summary>
public class TreasuryGateTests
{
    [Theory]
    [InlineData(null, 5000, false)]
    [InlineData("", 5000, false)]
    [InlineData("0", 5000, false)]
    [InlineData("abc", 5000, false)]
    [InlineData("-100", 5000, false)]
    public void Without_a_valid_cap_nothing_is_deferred(string? cap, decimal amount, bool expected)
        => Assert.Equal(expected, TreasuryApprovalGate.ShouldDefer(cap, amount));

    [Theory]
    [InlineData("1000", 999.99, false)]
    [InlineData("1000", 1000, true)]
    [InlineData("1000", 5000, true)]
    [InlineData("1000", 0, false)]
    public void At_or_above_the_cap_the_payment_waits_for_approval(string cap, decimal amount, bool expected)
        => Assert.Equal(expected, TreasuryApprovalGate.ShouldDefer(cap, amount));
}
