using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٨٠ — حجز تليفوني برابط دفع: الموظف يُنشئ رابطًا لتذكرة عليها مبلغ متبقٍّ،
/// العميل يرى المبلغ ويُقرّ بالتحويل، والإقرار لا يدخل الخزينة ولا يسدّد التذكرة.
/// </summary>
public class PaymentLinkTests
{
    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, PaymentLinkService links, Actor owner, Actor otherClerk, int ticketId, int paidTicketId)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var o1 = new Office { Code = "OF1", Name = "مكتب طهطا", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, WalletNumber = "01001234567", InstaPayAddress = "tah@insta" };
        var o2 = new Office { Code = "OF2", Name = "مكتب أسيوط", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(o1, o2); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "own", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk2 = new AppUser { UserName = "cl2", FullName = "موظف أسيوط", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = o2.Id };
        db.Users.AddRange(owner, clerk2); await db.SaveChangesAsync();
        var trip = new Trip
        {
            Code = "T-PL", LineName = "طهطا - أسيوط", OriginCity = "طهطا", DestinationCity = "أسيوط", BusNumber = "7",
            SeatCapacity = 40, TicketPrice = 100m, Status = TripStatus.Scheduled, OfficeId = o1.Id,
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(5), ArrivalAtUtc = fx.Clock.UtcNow.AddHours(8), CreatedAtUtc = fx.Clock.UtcNow, CreatedByUserId = owner.Id
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var t1 = new Ticket
        {
            TicketNumber = "T-0001", TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب تليفون", PassengerPhone = "01000000011",
            Price = 100m, PaidAmount = 40m, Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id, OfficeId = o1.Id
        };
        var t2 = new Ticket
        {
            TicketNumber = "T-0002", TripId = trip.Id, SeatNumber = 4, PassengerName = "راكب دافع", Price = 100m, PaidAmount = 100m,
            Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id, OfficeId = o1.Id
        };
        db.Tickets.AddRange(t1, t2); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        return (fx, db, new PaymentLinkService(db, fx.Clock, audit),
            new Actor(owner.Id, "own", Role.Owner, "اختبار"),
            new Actor(clerk2.Id, "cl2", Role.BookingClerk, "اختبار", o2.Id), t1.Id, t2.Id);
    }

    [Fact(DisplayName = "البند ٨٠: رابط دفع للتذكرة بمبلغها المتبقي، يُعاد استخدامه، والإقرار مرة واحدة ولا يسدّد التذكرة")]
    public async Task Link_Created_Claimed_Once_NoMoney()
    {
        var (fx, db, links, owner, _, ticketId, _) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var r = await links.CreateForTicketAsync(owner, ticketId);
        Assert.True(r.Succeeded, r.Error);
        var link = r.Value!;
        Assert.Equal(60m, link.Amount);                       // ١٠٠ − ٤٠ مدفوع
        Assert.Equal(18, link.Token.Length);
        Assert.True(link.ExpiresAtUtc > fx.Clock.UtcNow);

        // نفس التذكرة بنفس المبلغ ⇒ نفس الرابط (لا روابط مكرّرة سارية).
        var again = await links.CreateForTicketAsync(owner, ticketId);
        Assert.True(again.Succeeded, again.Error);
        Assert.Equal(link.Token, again.Value!.Token);
        Assert.Equal(1, await db.PaymentLinks.CountAsync());

        var view = await links.GetAsync(link.Token);
        Assert.NotNull(view);
        Assert.Equal(60m, view!.Due);
        Assert.Equal("مكتب طهطا", view.Office!.Name);
        Assert.True(view.Open);

        var treasuryBefore = await db.TreasuryTransactions.CountAsync();
        Assert.True((await links.ClaimAsync(link.Token, "تحويل 123456")).Succeeded);
        Assert.True((await links.ClaimAsync(link.Token, "محاولة ثانية")).Succeeded);   // مرة واحدة بلا خطأ
        var stored = await db.PaymentLinks.AsNoTracking().FirstAsync(l => l.Id == link.Id);
        Assert.NotNull(stored.ClaimedAtUtc);
        Assert.Equal("تحويل 123456", stored.ClaimNote);
        Assert.Equal(treasuryBefore, await db.TreasuryTransactions.CountAsync());       // لا حركة خزينة
        var ticket = await db.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        Assert.Equal(40m, ticket.PaidAmount);                                          // لم تُسدَّد تلقائيًا
    }

    [Fact(DisplayName = "البند ٨٠: لا رابط لتذكرة مسدَّدة أو لمكتب آخر، والرابط المنتهي يُرفض إقراره")]
    public async Task Link_Guards()
    {
        var (fx, db, links, owner, otherClerk, ticketId, paidTicketId) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        var paid = await links.CreateForTicketAsync(owner, paidTicketId);
        Assert.False(paid.Succeeded);
        Assert.Equal("nothing_due", paid.Code);

        var foreign = await links.CreateForTicketAsync(otherClerk, ticketId);
        Assert.False(foreign.Succeeded);
        Assert.Equal("forbidden", foreign.Code);

        var r = await links.CreateForTicketAsync(owner, ticketId, validHours: 1);
        Assert.True(r.Succeeded, r.Error);
        var link = await db.PaymentLinks.FirstAsync(l => l.Id == r.Value!.Id);
        link.ExpiresAtUtc = fx.Clock.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();

        var view = await links.GetAsync(link.Token);
        Assert.NotNull(view);
        Assert.True(view!.Expired);
        var claim = await links.ClaimAsync(link.Token, "متأخر");
        Assert.False(claim.Succeeded);
        Assert.Equal("expired", claim.Code);
        Assert.Null((await links.GetAsync("لا-يوجد-هكذا")));
    }
}
