using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// سوق المقاعد بين المكاتب (قرار المالك ٢٥ ديسمبر): فتح كرسي محدد لمكتب آخر — دائم بلا رجوع تلقائي،
/// والمكتب الثاني يعيده بضغطة. المال كله (تذكرة + خزنة + قيد) لمكتب المكتب الذي باع، ولا عمولة ولا مطالبة
/// على مكتب الرحلة. لا فتح لكرسي مبيع أو مثبَّت أو مفتوح لمكتب آخر.
/// </summary>
public class SeatMarketTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office OwnerOffice, Office BuyerOffice, Actor Owner,
        Actor BuyerClerk, Trip Trip, SeatMarketService Market, BookingService Booking);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var a = new Office { Code = "MA", Name = "مكتب صاحب الرحلة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var b = new Office { Code = "MB", Name = "مكتب المشتري", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(a, b);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "smOwner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var buyerClerk = new AppUser { UserName = "smBuyer", FullName = "موظف المشتري", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = b.Id };
        db.Users.AddRange(owner, buyerClerk);
        await db.SaveChangesAsync();
        var ownerActor = new Actor(owner.Id, "smOwner", Role.Owner, "اختبار");
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(ownerActor, new CreateBusRequest { Number = "B-SM1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = a.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(ownerActor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000901", OfficeId = a.Id })).Value!;
        var trip = (await trips.CreateAsync(ownerActor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-25", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = a.Id
        })).Value!;
        return new Fx(fx, db, a, b, ownerActor,
            new Actor(buyerClerk.Id, "smBuyer", Role.BookingClerk, "اختبار", b.Id),
            trip, new SeatMarketService(db, audit, fx.Clock), new BookingService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "فتح كرسي ١٢ لمكتب آخر: يبيعه هو وحده، والتذكرة والخزنة والقيد كلها على مكتبه ولا سطر لمكتب الرحلة")]
    public async Task Delegated_Seat_Sold_By_Buyer_Office_Posts_Everything_To_It()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var opened = await f.Market.OpenAsync(f.Owner, f.Trip.Id, 12, f.BuyerOffice.Id, "اتفاق توزيع");
        Assert.True(opened.Succeeded, opened.Error);

        // موظف مكتب ثالث لا يبيع الكرسي المُفتح لغيره.
        var thirdClerk = new Actor(f.Owner.UserId, "clerkC", Role.BookingClerk, "اختبار", 999999);
        var byThird = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = 12, PassengerName = "راكب ج", PassengerPhone = "01000000908", PaidCash = 400m
        }, thirdClerk);
        Assert.False(byThird.Succeeded);
        Assert.Equal("seat_delegated", byThird.Code);

        // المكتب المشتري يبيعه، والمال كله له.
        var byBuyer = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = 12, PassengerName = "راكب ب", PassengerPhone = "01000000903", PaidCash = 400m
        }, f.BuyerClerk);
        Assert.True(byBuyer.Succeeded, byBuyer.Error);
        var ticket = byBuyer.Value!;
        Assert.Equal(f.BuyerOffice.Id, ticket.OfficeId);

        var movement = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .SingleAsync(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.In);
        Assert.Equal(400m, movement.Amount);
        Assert.Equal(f.BuyerOffice.Id, movement.OfficeId);

        var entry = await f.Ctx.JournalEntries.AsNoTracking()
            .FirstAsync(e => e.SourceType == "treasury" && e.SourceId == movement.Id.ToString());
        var lines = await f.Ctx.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Contains(lines, l => l.AccountCode == AccountingService.OfficeCashCode(f.BuyerOffice.Id) && l.Debit == 400m);
        Assert.DoesNotContain(lines, l => l.AccountCode == AccountingService.OfficeCashCode(f.OwnerOffice.Id));
        Assert.Equal(400m, lines.Sum(l => l.Debit));
        Assert.Equal(400m, lines.Sum(l => l.Credit));
    }

    [Fact(DisplayName = "الفتح دائم: لا يعود تلقائيًا، والإعادة بضغطة من المكتب الثاني فقط، وبعدها يعود الكرسي لصاحبه")]
    public async Task Return_Is_Manual_By_Buyer_And_Restores_Ownership()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var opened = await f.Market.OpenAsync(f.Owner, f.Trip.Id, 5, f.BuyerOffice.Id, null);
        Assert.True(opened.Succeeded, opened.Error);
        var row = opened.Value!;

        // لا رجوع تلقائي: بعد أي وقت يبقى مفتوحًا.
        Assert.Equal("open", (await f.Market.OpenForSeatAsync(f.Trip.Id, 5))!.Status);

        // مكتب الرحلة لا يعيده نيابةً عن المشتري (بلا إدارة عليا).
        var ownerClerk = new Actor(f.Owner.UserId, "clerkA", Role.BookingClerk, "اختبار", f.OwnerOffice.Id);
        Assert.False((await f.Market.ReturnAsync(ownerClerk, row.Id, null)).Succeeded);

        var back = await f.Market.ReturnAsync(f.BuyerClerk, row.Id, "لا نحتاجه");
        Assert.True(back.Succeeded, back.Error);
        Assert.Equal("returned", back.Value!.Status);
        Assert.Equal(f.BuyerClerk.UserName, back.Value.ReturnedByName);
        Assert.Null(await f.Market.OpenForSeatAsync(f.Trip.Id, 5));

        // بعد الإعادة: مكتب الرحلة يبيع الكرسي نفسه.
        var sale = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = 5, PassengerName = "راكب أ", PassengerPhone = "01000000904", PaidCash = 400m
        }, f.Owner);
        Assert.True(sale.Succeeded, sale.Error);
        Assert.Equal(f.OwnerOffice.Id, sale.Value!.OfficeId);
    }

    [Fact(DisplayName = "لا يُفتح كرسي مبيع، ولا مثبَّت هاتفيًا، ولا مفتوح لمكتبين في وقت واحد")]
    public async Task Cannot_Open_Sold_Held_Or_Double_Delegated_Seat()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        Assert.True((await f.Market.OpenAsync(f.Owner, f.Trip.Id, 7, f.BuyerOffice.Id, null)).Succeeded);
        var twice = await f.Market.OpenAsync(f.Owner, f.Trip.Id, 7, f.BuyerOffice.Id, null);
        Assert.False(twice.Succeeded);
        Assert.Equal("already_open", twice.Code);

        var holds = new HoldService(f.Ctx, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);
        Assert.True((await holds.CreateAsync(f.Trip.Id, 8, "مثبَّت", "01000000905", 15, f.Owner)).Succeeded);
        var held = await f.Market.OpenAsync(f.Owner, f.Trip.Id, 8, f.BuyerOffice.Id, null);
        Assert.False(held.Succeeded);
        Assert.Equal("seat_held", held.Code);

        var sold = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = 9, PassengerName = "راكب", PassengerPhone = "01000000906", PaidCash = 400m
        }, f.Owner);
        Assert.True(sold.Succeeded, sold.Error);
        var soldOpen = await f.Market.OpenAsync(f.Owner, f.Trip.Id, 9, f.BuyerOffice.Id, null);
        Assert.False(soldOpen.Succeeded);
        Assert.Equal("seat_sold", soldOpen.Code);
    }

    [Fact(DisplayName = "لا تُعاد حقوق كرسي بيعت تذكرته — الإلغاء أولًا بقيد عكسي")]
    public async Task Cannot_Return_Sold_Seat()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var opened = await f.Market.OpenAsync(f.Owner, f.Trip.Id, 3, f.BuyerOffice.Id, null);
        Assert.True(opened.Succeeded, opened.Error);
        var sale = await f.Booking.BookSeatAsync(new BookSeatRequest
        {
            TripId = f.Trip.Id, SeatNumber = 3, PassengerName = "راكب", PassengerPhone = "01000000907", PaidCash = 400m
        }, f.BuyerClerk);
        Assert.True(sale.Succeeded, sale.Error);

        var back = await f.Market.ReturnAsync(f.BuyerClerk, opened.Value!.Id, null);
        Assert.False(back.Succeeded);
        Assert.Equal("seat_sold", back.Code);
        Assert.Equal("open", (await f.Market.OpenForSeatAsync(f.Trip.Id, 3))!.Status);
    }
}
