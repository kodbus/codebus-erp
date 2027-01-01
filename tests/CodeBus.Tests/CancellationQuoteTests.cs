using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أرقام الإلغاء (أمر المالك ٢٥ ديسمبر): الرسم يُحسب من وقت تحرك الرحلة بالساعات، ويُعرض للكاشير
/// قبل التأكيد برقم، وسياسة عدم الحضور لا تُطبَّق إلا بمفتاحها. كل حالة هنا بأرقامها الحقيقية.
/// </summary>
public class CancellationQuoteTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Clerk, Actor Manager,
        Trip Trip, int TicketId, SettingsService Settings, RefundPolicyService Policy, BookingService Booking);

    private static readonly RefundPolicyService.Tier[] Tiers =
    {
        new(48, 20), new(24, 50), new(6, 75), new(0, 100)
    };

    /// <summary>رحلة تنطلق بعد <paramref name="hoursBefore"/> ساعة من الآن، وتذكرة مدفوعة ٤٠٠.</summary>
    private static async Task<Fx> SetupAsync(double hoursBefore)
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "CQ", Name = "مكتب الشرائح", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerkCQ", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var manager = new AppUser { UserName = "mgrCQ", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(clerk, manager);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "clerkCQ", Role.BookingClerk, "اختبار", office.Id);
        var mgrActor = new Actor(manager.Id, "mgrCQ", Role.Manager, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(mgrActor, new CreateBusRequest { Number = "B-CQ1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgrActor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000333", OfficeId = office.Id })).Value!;
        var tripResult = await trips.CreateAsync(mgrActor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        });
        Assert.True(tripResult.Succeeded, tripResult.Error);
        var trip = tripResult.Value!;

        var booking = new BookingService(db, fx.Clock, audit);
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 5, PassengerName = "راكب الشرائح", PassengerPhone = "01000000344",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);

        // موعد التحرك يُضبط بعد البيع (البيع لا يُصدر تذكرة على رحلة منتهية)، ثم يُقاس الرسم بالساعات.
        trip.DepartureAtUtc = fx.Clock.UtcNow.AddHours(hoursBefore);
        await db.SaveChangesAsync();

        var settings = new SettingsService(db);
        var policy = new RefundPolicyService(settings, db);
        await policy.SaveAsync(Tiers, "forfeit", false);
        return new Fx(fx, db, office, actor, mgrActor, trip, sale.Value!.First().Id, settings, policy, booking);
    }

    private static async Task<(decimal Paid, int Percent, decimal Fee, decimal Refund)> QuoteAsync(Fx f, CancellationToken ct = default)
    {
        var svc = new CancellationService(f.Ctx, f.Booking, f.Settings, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);
        var q = await svc.QuoteAsync(f.Clerk, f.TicketId, ct);
        Assert.True(q.Succeeded, q.Error);
        return (q.Value!.Paid, q.Value!.FeePercent, q.Value!.Fee, q.Value!.Refund);
    }

    [Fact(DisplayName = "قبل ٤٨ ساعة: شريحة ٢٠٪ — من ٤٠٠ يُرد ٣٢٠ ويبقى ٨٠")]
    public async Task Quote_50_Hours_Before_Is_20_Percent()
    {
        var f = await SetupAsync(50);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var q = await QuoteAsync(f);
        Assert.Equal(400m, q.Paid);
        Assert.Equal(20, q.Percent);
        Assert.Equal(80m, q.Fee);
        Assert.Equal(320m, q.Refund);
    }

    [Fact(DisplayName = "بين ٢٤ و٤٨ ساعة: شريحة ٥٠٪ — من ٤٠٠ يُرد ٢٠٠ ويبقى ٢٠٠")]
    public async Task Quote_30_Hours_Before_Is_50_Percent()
    {
        var f = await SetupAsync(30);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var q = await QuoteAsync(f);
        Assert.Equal(50, q.Percent);
        Assert.Equal(200m, q.Fee);
        Assert.Equal(200m, q.Refund);
    }

    [Fact(DisplayName = "أقل من ٢٤ ساعة: شريحة ٧٥٪ — من ٤٠٠ يُرد ١٠٠ ويبقى ٣٠٠")]
    public async Task Quote_10_Hours_Before_Is_75_Percent()
    {
        var f = await SetupAsync(10);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var q = await QuoteAsync(f);
        Assert.Equal(75, q.Percent);
        Assert.Equal(300m, q.Fee);
        Assert.Equal(100m, q.Refund);
    }

    [Fact(DisplayName = "بعد تحرك الرحلة: ١٠٠٪ — لا يُرد شيء")]
    public async Task Quote_After_Departure_Is_100_Percent()
    {
        var f = await SetupAsync(-2);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var q = await QuoteAsync(f);
        Assert.Equal(100, q.Percent);
        Assert.Equal(400m, q.Fee);
        Assert.Equal(0m, q.Refund);
    }

    [Fact(DisplayName = "الطلب يحفظ أرقام الشريحة وقت الطلب، لا رقمًا مكتوبًا بيد")]
    public async Task Request_Stores_Quote_Numbers()
    {
        var f = await SetupAsync(30);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new CancellationService(f.Ctx, f.Booking, f.Settings, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);
        var req = await svc.RequestAsync(f.Clerk, f.TicketId, "ظرف طارئ", null, "cash", null);
        Assert.True(req.Succeeded, req.Error);
        var row = req.Value!;
        Assert.Equal(400m, row.PaidAmount);
        Assert.Equal(50, row.FeePercent);
        Assert.Equal(200m, row.FeeAmount);
        Assert.Equal(200m, row.Amount);
        Assert.NotNull(row.QuotedAtUtc);

        // ولا يُقبل رقم مخالف للشرائح من شاشة تعديل المسار.
        var mgrActor = f.Manager;
        var bad = await svc.UpdateRouteAsync(mgrActor, row.Id, 400m, "cash", null, null);
        Assert.False(bad.Succeeded);
        Assert.Equal("amount_from_policy", bad.Code);
    }

    [Fact(DisplayName = "تغيّر الرسم بعد الموافقة: لا يخرج مبلغ مخالف — يعود الطلب للموافقة بالرقم الجديد")]
    public async Task Payout_Blocks_When_Quote_Changed_After_Approval()
    {
        var f = await SetupAsync(50);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new CancellationService(f.Ctx, f.Booking, f.Settings, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);
        var req = await svc.RequestAsync(f.Clerk, f.TicketId, "ظرف طارئ", null, "cash", null);
        Assert.True(req.Succeeded, req.Error);
        var approved = await svc.DecideAsync(f.Manager, req.Value!.Id, true, "موافق");
        Assert.True(approved.Succeeded, approved.Error);

        // الوقت يمضي: الرحلة تقترب إلى ١٠ ساعات → الشريحة ٧٥٪ والمرتجع ١٠٠ بدل ٣٢٠ المعتمدة.
        var trip = await f.Ctx.Trips.FirstAsync(t => t.Id == f.Trip.Id);
        trip.DepartureAtUtc = f.Db.Clock.UtcNow.AddHours(10);
        await f.Ctx.SaveChangesAsync();

        var pay = await svc.PayAsync(f.Manager, req.Value!.Id);
        Assert.False(pay.Succeeded);
        Assert.Equal("quote_changed", pay.Code);

        var after = await f.Ctx.CancellationRequests.AsNoTracking().FirstAsync(r => r.Id == req.Value!.Id);
        Assert.Equal("pending_approval", after.Status);
        Assert.Equal(100m, after.Amount);
        Assert.Equal(75, after.FeePercent);
        var ticket = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId);
        Assert.Equal(TicketStatus.Issued, ticket.Status);
    }

    [Fact(DisplayName = "الدورة كاملة: طلب ← موافقة ← صرف ٣٢٠، والتذكرة تُلغى بلا حذف")]
    public async Task Full_Flow_Pays_Quoted_Refund_And_Cancels_Without_Deleting()
    {
        var f = await SetupAsync(50);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new CancellationService(f.Ctx, f.Booking, f.Settings, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);
        var req = await svc.RequestAsync(f.Clerk, f.TicketId, "ظرف طارئ", null, "cash", null);
        Assert.True(req.Succeeded, req.Error);
        Assert.True((await svc.DecideAsync(f.Manager, req.Value!.Id, true, "موافق")).Succeeded);

        var pay = await svc.PayAsync(f.Manager, req.Value!.Id);
        Assert.True(pay.Succeeded, pay.Error);

        var refunds = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == f.TicketId && m.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Single(refunds);
        Assert.Equal(320m, refunds[0].Amount);

        var ticket = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId);
        Assert.Equal(TicketStatus.Cancelled, ticket.Status);
        Assert.NotNull(ticket.CancelledAtUtc);
        Assert.Equal("paid", (await f.Ctx.CancellationRequests.AsNoTracking().FirstAsync(r => r.Id == req.Value!.Id)).Status);
    }

    [Fact(DisplayName = "عدم الحضور مطفأ افتراضيًا: لا يُرد شيء ولو كانت السياسة «النصف»")]
    public async Task NoShow_Is_Not_Applied_When_Switch_Is_Off()
    {
        var f = await SetupAsync(-2);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await f.Policy.SaveAsync(Tiers, "half", false);

        var result = await f.Booking.MarkNoShowAsync(f.TicketId, f.Clerk);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(0m, result.Value!.Refunded);
        var refunds = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == f.TicketId && m.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Empty(refunds);
    }

    [Fact(DisplayName = "عدم الحضور مفعّل + سياسة «النصف»: من ٤٠٠ يُرد ٢٠٠")]
    public async Task NoShow_Half_When_Switch_Is_On()
    {
        var f = await SetupAsync(-2);
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await f.Policy.SaveAsync(Tiers, "half", true);

        var result = await f.Booking.MarkNoShowAsync(f.TicketId, f.Clerk);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(200m, result.Value!.Refunded);
        var refunds = await f.Ctx.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == f.TicketId && m.Direction == LedgerDirection.Out).ToListAsync();
        Assert.Single(refunds);
        Assert.Equal(200m, refunds[0].Amount);
    }
}
