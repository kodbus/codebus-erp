using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>فتح عدة كراسي لمكتب آخر: قراءة أرقام الكراسي من نص حر (طلب المالك ٢٦ ديسمبر).</summary>
public class SeatListParseTests
{
    [Fact(DisplayName = "أرقام مفصولة بفاصلة عربية أو إنجليزية أو مسافة")]
    public void Parse_Mixed_Separators()
    {
        var (seats, err) = SeatMarketService.ParseSeats("18، 19 20");
        Assert.Null(err);
        Assert.Equal(new[] { 18, 19, 20 }, seats);
    }

    [Fact(DisplayName = "مدى 18-22 يُفكّ إلى خمسة كراسي")]
    public void Parse_Range()
    {
        var (seats, err) = SeatMarketService.ParseSeats("18-22");
        Assert.Null(err);
        Assert.Equal(new[] { 18, 19, 20, 21, 22 }, seats);
    }

    [Fact(DisplayName = "خليط مدى وأرقام، والتكرار يُزال والترتيب تصاعدي")]
    public void Parse_Mixed_With_Duplicates()
    {
        var (seats, err) = SeatMarketService.ParseSeats("20، 18-19، 18");
        Assert.Null(err);
        Assert.Equal(new[] { 18, 19, 20 }, seats);
    }

    [Fact(DisplayName = "نص غير مفهوم يُرفض برسالة عربية، ولا يُنفَّذ شيء")]
    public void Parse_Invalid()
    {
        var (seats, err) = SeatMarketService.ParseSeats("كرسي");
        Assert.NotNull(err);
        Assert.Empty(seats);
        var (seats2, err2) = SeatMarketService.ParseSeats("22-18");
        Assert.NotNull(err2);
        Assert.Empty(seats2);
        var (_, err3) = SeatMarketService.ParseSeats("  ");
        Assert.NotNull(err3);
    }
}
