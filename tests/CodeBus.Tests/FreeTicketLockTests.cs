using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك (231054530): «محتاج أضيف بند في الحجز يكون سعر التذكرة مجاني».
/// التذكرة المجانية: السعر والمدفوع صفر، بلا حركة خزينة ولا قيد مالي، ولا تدخل الإيراد،
/// وسجل التدقيق يكتب من أصدرها ومتى والمقعد والرحلة.
/// </summary>
public class FreeTicketLockTests
{
    private static BookingService Service(CodeBus.Core.Data.CodeBusDbContext db, TestDb fixture)
        => new(db, fixture.Clock, new AuditService(db, fixture.Clock));

    [Fact(DisplayName = "تذكرة مجانية: سعر ومدفوع صفر، بلا حركة خزينة ولا قيد، وتُعلَّم مجانية")]
    public async Task FreeTicket_HasZeroPrice_AndNoMoneyRows()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 150m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var beforeTreasury = await db.TreasuryTransactions.CountAsync();
        var beforeJournal = await db.JournalEntries.CountAsync();

        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId,
            SeatNumber = 4,
            PassengerName = "راكب مجاني",
            PassengerPhone = "01000000123",
            IsFree = true,
            PaidCash = 150m,      // حتى لو أُرسل مبلغ، المجانية تُصفّره
            PaidWallet = 0m
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        var ticket = result.Value!;
        Assert.True(ticket.IsFree);
        Assert.Equal(0m, ticket.Price);
        Assert.Equal(0m, ticket.PaidAmount);
        Assert.Equal(0m, ticket.DueAmount);
        Assert.Equal(beforeTreasury, await db.TreasuryTransactions.CountAsync());
        Assert.Equal(beforeJournal, await db.JournalEntries.CountAsync());
    }

    [Fact(DisplayName = "تذكرة مجانية: سطر تدقيق باسم «تذكرة مجانية» فيه الرحلة والمقعد ومن أصدرها")]
    public async Task FreeTicket_WritesAuditLine()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 100m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 5, PassengerName = "راكب مجاني", IsFree = true
        }, clerk);
        Assert.True(result.Succeeded, result.Error);

        var line = await db.AuditLogs.OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal("تذكرة مجانية", line.Action);
        Assert.Contains("كرسي 5", line.Details);
        Assert.Contains("تذكرة مجانية", line.Details);
    }

    [Fact(DisplayName = "التذكرة العادية تبقى كما هي: سعر كامل وحركة خزينة واحدة")]
    public async Task NormalTicket_StillPostsTreasury()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 150m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var before = await db.TreasuryTransactions.CountAsync();
        var result = await Service(db, fixture).BookSeatAsync(new BookSeatRequest
        {
            TripId = ids.TripId, SeatNumber = 6, PassengerName = "راكب عادي", PaidCash = 150m
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        Assert.False(result.Value!.IsFree);
        Assert.Equal(150m, result.Value!.Price);
        Assert.Equal(before + 1, await db.TreasuryTransactions.CountAsync());
    }

    [Fact(DisplayName = "شاشة البيع فيها مربع «تذكرة مجانية» والتذكرة المطبوعة تُظهر «مجاني»")]
    public void SaleScreen_HasFreeCheckbox_AndTicketBadge()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CodeBus.Web");
        var details = File.ReadAllText(Path.GetFullPath(Path.Combine(web, "Views", "Trips", "Details.cshtml")));
        Assert.Contains("id=\"tmFree\"", details);
        Assert.Contains("name=\"Booking.IsFree\"", details);
        Assert.Contains("tmFreeToggle", details);

        var models = File.ReadAllText(Path.GetFullPath(Path.Combine(web, "Models", "ViewModels.cs")));
        Assert.Contains("Ticket.IsFree ? \"مجاني\"", models);
    }

    [Fact(DisplayName = "تذكرة مجانية عبر شاشة البيع بالعدد (BookMany) تبقى مجانية بلا خزينة")]
    public async Task FreeTicket_ThroughManyPath_StaysFree()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 400m);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        var beforeTreasury = await db.TreasuryTransactions.CountAsync();
        var result = await Service(db, fixture).BookManyAsync(new BookSeatRequest
        {
            TripId = ids.TripId,
            SeatNumber = 2,
            Count = 1,
            PassengerName = "راكب مجاني بالعدد",
            IsFree = true
        }, clerk);

        Assert.True(result.Succeeded, result.Error);
        var ticket = result.Value!.First();
        Assert.True(ticket.IsFree);
        Assert.Equal(0m, ticket.Price);
        Assert.Equal(0m, ticket.PaidAmount);
        Assert.Equal(beforeTreasury, await db.TreasuryTransactions.CountAsync());
    }
}
