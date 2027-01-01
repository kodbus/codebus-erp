using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// إلغاء الحجز المدفوع كطلب موافقة (أمر المالك ٢٤ ديسمبر): المفتاح مطفأ افتراضيًا فيبقى السلوك القديم،
/// وعند تشغيله يمر الإلغاء بدورة طلب ← موافقة/رفض ← صرف منفصل، والتذكرة تبقى سارية حتى الصرف.
/// </summary>
public class CancellationApprovalTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Office OtherOffice, Actor Clerk, Actor Manager, Trip Trip, int TicketId, SettingsService Settings);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "CA", Name = "مكتب الإلغاء", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "CB", Name = "مكتب آخر", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(office, other);
        await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerkCA", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var manager = new AppUser { UserName = "mgrCA", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(clerk, manager);
        await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "clerkCA", Role.BookingClerk, "اختبار", office.Id);
        var mgrActor = new Actor(manager.Id, "mgrCA", Role.Manager, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var fleet = new FleetService(db, fx.Clock, audit);
        var trips = new TripService(db, fx.Clock, audit);
        var bus = (await fleet.CreateBusAsync(mgrActor, new CreateBusRequest { Number = "B-CA1", SeatCapacity = 40, BusType = "مكيفة", OfficeId = office.Id })).Value!;
        var driver = (await fleet.CreateDriverAsync(mgrActor, new CreateDriverRequest { FullName = "سائق", Phone = "01000000222", OfficeId = office.Id })).Value!;
        var tripResult = await trips.CreateAsync(mgrActor, new CreateTripRequest
        {
            LineName = "طهطا ← رمسيس", OriginCity = "طهطا", DestinationCity = "رمسيس",
            Date = "2026-12-24", Time = "20:00", BusNumber = bus.Number, BusId = bus.Id, DriverId = driver.Id,
            TicketPrice = 400m, OfficeId = office.Id
        });
        Assert.True(tripResult.Succeeded, tripResult.Error);
        var trip = tripResult.Value!;
        var booking = new BookingService(db, fx.Clock, new AuditService(db, fx.Clock));
        var sale = await booking.BookManyAsync(new BookSeatRequest
        {
            TripId = trip.Id, Count = 1, SeatNumber = 2, PassengerName = "راكب إلغاء", PassengerPhone = "01000000233",
            PaidCash = 400m
        }, actor);
        Assert.True(sale.Succeeded, sale.Error);
        return new Fx(fx, db, office, other, actor,
            new Actor(manager.Id, "mgrCA", Role.Manager, "اختبار", office.Id),
            trip, sale.Value!.First().Id, new SettingsService(db));
    }

    [Fact(DisplayName = "المفتاح مطفأ افتراضيًا: الإلغاء يعمل مباشرة بلا طلب موافقة")]
    public async Task Flag_Off_Keeps_Direct_Cancel()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        var svc = new CancellationService(f.Ctx, new BookingService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock)),
            f.Settings, new AuditService(f.Ctx, f.Db.Clock), f.Db.Clock);

        Assert.False(await svc.NeedsApprovalAsync());
        var cancel = await new BookingService(f.Ctx, f.Db.Clock, new AuditService(f.Ctx, f.Db.Clock))
            .CancelTicketAsync(f.TicketId, "إلغاء مباشر", f.Clerk);
        Assert.True(cancel.Succeeded, cancel.Error);
        Assert.Empty(await f.Ctx.CancellationRequests.ToListAsync());
    }

    [Fact(DisplayName = "المفتاح مشغّل: طلب ← تعديل مسار ← موافقة ← صرف، والتذكرة سارية حتى الصرف")]
    public async Task Full_Flow_When_Flag_On()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await f.Settings.SetAsync(CancellationService.NeedsApprovalKey, "1");
        var audit = new AuditService(f.Ctx, f.Db.Clock);
        var svc = new CancellationService(f.Ctx, new BookingService(f.Ctx, f.Db.Clock, audit), f.Settings, audit, f.Db.Clock);

        Assert.True(await svc.NeedsApprovalAsync());
        var created = await svc.RequestAsync(f.Clerk, f.TicketId, "الراكب ألغى", null, "cash", null);
        Assert.True(created.Succeeded, created.Error);
        var req = created.Value!;
        Assert.Equal("pending_approval", req.Status);

        // التذكرة سارية ولم تُرحّل أي حركة إضافية
        var ticket = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId);
        Assert.NotEqual(TicketStatus.Cancelled, ticket.Status);
        var movesBefore = await f.Ctx.TreasuryTransactions.CountAsync();

        // تعديل المسار قبل الموافقة مسموح (الطريقة والسبب)، والمبلغ يبقى رقم الشرائح لا يُكتب يدويًا
        var edited = await svc.UpdateRouteAsync(f.Clerk, req.Id, 400m, "transfer", null, "خصم إداري 50");
        Assert.True(edited.Succeeded, edited.Error);
        Assert.Equal(400m, edited.Value!.Amount);
        Assert.Equal("transfer", edited.Value.PayoutMethod);
        Assert.Equal("amount_from_policy", (await svc.UpdateRouteAsync(f.Clerk, req.Id, 350m, "transfer", null, null)).Code);

        // الموظف لا يعتمد طلبه
        Assert.False((await svc.DecideAsync(f.Clerk, req.Id, true, null)).Succeeded);
        var approved = await svc.DecideAsync(f.Manager, req.Id, true, "موافق");
        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal("awaiting_payout", approved.Value!.Status);
        Assert.Equal(movesBefore, await f.Ctx.TreasuryTransactions.CountAsync()); // الموافقة لا تصرف

        // بعد الموافقة لا يُعدَّل المسار
        Assert.Equal("not_pending", (await svc.UpdateRouteAsync(f.Clerk, req.Id, 100m, "cash", null, null)).Code);

        var paid = await svc.PayAsync(f.Manager, req.Id);
        Assert.True(paid.Succeeded, paid.Error);
        Assert.Equal("paid", paid.Value!.Status);
        var after = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId);
        Assert.Equal(TicketStatus.Cancelled, after.Status);
        Assert.True(await f.Ctx.TreasuryTransactions.CountAsync() > movesBefore);
        Assert.NotNull(paid.Value.PayoutTransactionId);
    }

    [Fact(DisplayName = "الرفض لا يمسّ التذكرة ولا الخزينة، والتبويبات والعدّادات صحيحة")]
    public async Task Reject_Leaves_Ticket_And_Counters_Work()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await f.Settings.SetAsync(CancellationService.NeedsApprovalKey, "1");
        var audit = new AuditService(f.Ctx, f.Db.Clock);
        var svc = new CancellationService(f.Ctx, new BookingService(f.Ctx, f.Db.Clock, audit), f.Settings, audit, f.Db.Clock);

        var created = await svc.RequestAsync(f.Clerk, f.TicketId, "طلب مرفوض", null, "cash", null);
        var rejected = await svc.DecideAsync(f.Manager, created.Value!.Id, false, "غير مستحق");
        Assert.True(rejected.Succeeded, rejected.Error);
        Assert.Equal("rejected", rejected.Value!.Status);
        var ticket = await f.Ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == f.TicketId);
        Assert.NotEqual(TicketStatus.Cancelled, ticket.Status);
        Assert.Equal("not_awaiting_payout", (await svc.PayAsync(f.Manager, created.Value.Id)).Code);

        var (counters, finished) = await svc.ListAsync(f.Manager, "finished");
        Assert.Equal(1, counters.Finished);
        Assert.Equal(0, counters.AwaitingApproval);
        Assert.Single(finished);

        var (mineCounters, mine) = await svc.ListAsync(f.Clerk, "mine");
        Assert.Equal(1, mineCounters.Mine);
        Assert.Single(mine);
    }
}
