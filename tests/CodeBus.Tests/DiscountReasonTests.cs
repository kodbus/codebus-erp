using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل «سبب الخصم» (أمر المالك ٢٨ ديسمبر): لا خصم بلا سبب، والسبب من قائمة جاهزة،
/// والنص الحر عند «أخرى» فقط، ويُسجَّل على التذكرة وفي سجل الحركة.
/// </summary>
public class DiscountReasonTests
{
    [Fact(DisplayName = "القائمة الجاهزة هي الخمسة بالضبط")]
    public void Reasons_Are_The_Five_Approved()
    {
        Assert.Equal(new[] { "زبون دائم", "عرض", "تعويض تأخير", "خطأ سابق", "أخرى" }, BookingService.DiscountReasons);
    }

    [Theory(DisplayName = "السبب من القائمة يُقبل كما هو")]
    [InlineData("زبون دائم", "زبون دائم")]
    [InlineData("عرض", "عرض")]
    [InlineData("تعويض تأخير", "تعويض تأخير")]
    [InlineData("خطأ سابق", "خطأ سابق")]
    public void Listed_Reasons_Pass(string raw, string expected)
        => Assert.Equal(expected, BookingService.NormalizeDiscountReason(raw));

    [Fact(DisplayName = "«أخرى» بلا نص لا تُقبل، وبالنص تُقبل مع سببها")]
    public void Other_Requires_Text()
    {
        Assert.Null(BookingService.NormalizeDiscountReason("أخرى"));
        Assert.Null(BookingService.NormalizeDiscountReason("أخرى: "));
        Assert.Null(BookingService.NormalizeDiscountReason("أخرى: ab"));
        Assert.Equal("أخرى: زبون غاضب", BookingService.NormalizeDiscountReason("أخرى: زبون غاضب"));
    }

    [Fact(DisplayName = "نص حر بلا اختيار من القائمة = بلا سبب، والفراغ = بلا سبب")]
    public void Free_Text_Without_Choice_Is_Rejected()
    {
        Assert.Null(BookingService.NormalizeDiscountReason("خصم لأني طيب"));
        Assert.Null(BookingService.NormalizeDiscountReason(""));
        Assert.Null(BookingService.NormalizeDiscountReason(null));
    }

    [Fact(DisplayName = "الخادم يرفض أي خصم بلا سبب قبل إنشاء التذكرة، والحقل يُخزَّن عليها")]
    public void Server_Rejects_Discount_Without_Reason()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var svc = File.ReadAllText(Path.Combine(dir!.FullName, "src", "CodeBus.Core", "Services", "BookingService.cs"));
        Assert.Contains("discount_reason_required", svc);
        Assert.Contains("NormalizeDiscountReason(request.DiscountReason)", svc);
        Assert.Contains("DiscountReason = discReason", svc);
        Assert.Contains("بسبب: {ticket.DiscountReason}", svc);
        var view = File.ReadAllText(Path.Combine(dir.FullName, "src", "CodeBus.Web", "Views", "Trips", "Details.cshtml"));
        Assert.Contains("name=\"Booking.DiscountReason\"", view);
        Assert.Contains("سبب الخصم", view);
        Assert.Contains("tmDiscReasonOther", view);
        var req = File.ReadAllText(Path.Combine(dir.FullName, "src", "CodeBus.Core", "Services", "Requests.cs"));
        Assert.Contains("public string? DiscountReason", req);
    }
}
