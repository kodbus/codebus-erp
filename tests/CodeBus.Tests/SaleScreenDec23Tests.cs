using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// تعديلات المالك على شاشة البيع (رسالته 232229313):
/// عدد الشنط ومبلغها، آخر ٤ أرقام من رقم المحوّل، قيمة الخصم بين السعر والإجمالي،
/// تأشير «الراكب بنت» واللون البمبي، وسطر «شنطة واحدة» أسفل التذكرة.
/// </summary>
public class SaleScreenDec23Tests
{
    private static BookingService Service(CodeBus.Core.Data.CodeBusDbContext db, TestDb fixture)
        => new(db, fixture.Clock, new AuditService(db, fixture.Clock));

    [Fact(DisplayName = "مبلغ الشنط يُضاف إلى الإجمالي ويُحفظ على التذكرة")]
    public async Task BagAmount_IsAdded_To_Total()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب شنط",
            Bags = 2, BagAmount = 50m, PaidCash = 150m
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        var t = result.Value!;
        Assert.Equal(2, t.BagCount);
        Assert.Equal(50m, t.BagAmount);
        Assert.Equal(0m, t.DueAmount);      // 100 سعر + 50 شنط − 150 مدفوع
    }

    [Fact(DisplayName = "مبلغ الشنط غير المدفوع يبقى متبقيًا على الراكب")]
    public async Task UnpaidBagAmount_StaysDue()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 2, PassengerName = "راكب شنطة",
            Bags = 1, BagAmount = 30m, PaidCash = 100m
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(30m, result.Value!.DueAmount);
    }

    [Fact(DisplayName = "آخر ٤ أرقام من رقم المحوّل تُحفظ كأرقام فقط وبأربعة كحد أقصى")]
    public async Task WalletLast4_IsNormalised()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 3, PassengerName = "راكب محفظة",
            PaidWallet = 100m, WalletLast4 = "0100-1234-5678"
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("5678", result.Value!.WalletLast4);
        Assert.Equal("5678", BookingService.NormalizeLast4("010012345678"));
        Assert.Null(BookingService.NormalizeLast4("لا أرقام"));
    }

    [Fact(DisplayName = "تأشير «الراكب بنت» يُحفظ ويظهر في خريطة المقاعد بلون بمبي")]
    public async Task FemaleSeat_IsSaved_AndMapShowsPink()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 4, PassengerName = "راكبة", IsFemale = true, PaidCash = 100m
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        Assert.True(result.Value!.IsFemale);

        var map = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Trips", "_BusMap.cshtml")));
        Assert.Contains("gt.IsFemale", map);
        Assert.Contains("girl", map);

        var css = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "wwwroot", "css", "site.css")));
        Assert.Contains(".bseat.girl", css);
    }

    [Fact(DisplayName = "شاشة البيع: الخصم بين السعر والإجمالي، وحُذفت الملاحظة وخانة الشنط القديمة")]
    public void SaleScreen_HasDiscountBetweenPriceAndTotal()
    {
        var details = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Trips", "Details.cshtml")));

        Assert.Contains("id=\"tmBagAmount\"", details);
        Assert.Contains("name=\"Booking.BagAmount\"", details);
        Assert.Contains("id=\"tmWallet4\"", details);
        Assert.Contains("name=\"Booking.WalletLast4\"", details);
        Assert.Contains("id=\"tmGirl\"", details);
        Assert.DoesNotContain("id=\"tmNote\"", details);
        // الخصم بعد السعر مباشرة
        var priceAt = details.IndexOf("id=\"tmPrice\"", StringComparison.Ordinal);
        var discAt = details.IndexOf("id=\"tmDisc\"", StringComparison.Ordinal);
        var totalAt = details.IndexOf("id=\"tmTotal\"", StringComparison.Ordinal);
        Assert.True(priceAt > 0 && discAt > priceAt && totalAt > discAt);
        // صف «طريقة الدفع» باقٍ حتى يصل قرار المالك
        Assert.Contains("id=\"tmPmw\"", details);
    }

    [Fact(DisplayName = "التذكرة المطبوعة: سطر «شنطة واحدة» أسفل التذكرة")]
    public void PrintedTicket_HasOneBagLine()
    {
        var view = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Tickets", "View.cshtml")));
        Assert.Contains("شنطة واحدة", view);
        var print = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Tickets", "Print.cshtml")));
        Assert.Contains("شنطة واحدة", print);
    }

    [Fact(DisplayName = "صف طريقة الدفع: حُذفت أزرار نقدي/محفظة/إنستاباي وبقي زر الاشتراك وحده")]
    public void PaymentRow_KeepsOnlySubscriptionButton()
    {
        var details = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web", "Views", "Trips", "Details.cshtml")));
        // داخل نافذة البيع (tmPmw) بقي زر الاشتراك وحده.
        var rowAt = details.IndexOf("id=\"tmPmw\"", StringComparison.Ordinal);
        Assert.True(rowAt > 0);
        var rowEnd = details.IndexOf("</div>", rowAt, StringComparison.Ordinal);
        var row = details.Substring(rowAt, rowEnd - rowAt);
        Assert.Contains("data-pm=\"sub\"", row);
        Assert.DoesNotContain("data-pm=\"cash\"", row);
        Assert.DoesNotContain("data-pm=\"wallet\"", row);
        Assert.DoesNotContain("data-pm=\"insta\"", row);
        // الخانات الأربعة للمبالغ باقية كما هي
        foreach (var f in new[] { "Booking.PaidCash", "Booking.PaidWallet", "Booking.PaidInsta", "Booking.PaidSub" })
            Assert.Contains(f, details);
    }
}
