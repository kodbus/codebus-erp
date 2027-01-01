using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

public class TreasuryTests
{
    [Fact(DisplayName = "الرصيد يزيد بقيمة التذكرة عند الحجز ويعود كما كان بعد الإلغاء")]
    public async Task Balance_FollowsBookingAndCancellation()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 10, price: 175.50m);
        var treasury = new TreasuryService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var booking = new BookingService(db, fixture.Clock, new AuditService(db, fixture.Clock));
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        Assert.Equal(0m, (await treasury.SummaryAsync()).Balance);

        var t1 = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب أول" }, clerk);
        var t2 = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 2, PassengerName = "راكب ثانٍ" }, clerk);
        Assert.True(t1.Succeeded && t2.Succeeded);

        var afterBooking = await treasury.SummaryAsync();
        Assert.Equal(351.00m, afterBooking.Balance);
        Assert.Equal(351.00m, afterBooking.TotalIn);
        Assert.Equal(0m, afterBooking.TotalOut);
        Assert.Equal(2, afterBooking.Count);

        var cancel = await booking.CancelTicketAsync(t1.Value!.Id, "إلغاء بطلب الراكب", clerk);
        Assert.True(cancel.Succeeded, cancel.Error);

        var afterCancel = await treasury.SummaryAsync();
        Assert.Equal(175.50m, afterCancel.Balance);
        Assert.Equal(351.00m, afterCancel.TotalIn);
        Assert.Equal(175.50m, afterCancel.TotalOut);
        Assert.Equal(3, afterCancel.Count);

        var reversal = await db.TreasuryTransactions.SingleAsync(t => t.Direction == LedgerDirection.Out);
        Assert.Equal(t1.Value.Price, reversal.Amount);
        Assert.Equal("إلغاء تذكرة", reversal.Category);
        Assert.Equal(t1.Value.TicketNumber, reversal.ReferenceNumber);
    }

    [Fact(DisplayName = "الحركات اليدوية: المحاسب يضيف دخلًا ومصروفًا، والموظف لا يملك الصلاحية")]
    public async Task ManualEntries_PermissionAndEffect()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, price: 100m);
        var treasury = new TreasuryService(db, fixture.Clock, new AuditService(db, fixture.Clock));

        var accountant = new Actor(ids.AccountantId, "accountant", Role.Accountant, null, ids.OfficeId);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, null, ids.OfficeId);

        Assert.True((await treasury.AddManualEntryAsync(accountant, LedgerDirection.In, 500m, "تحصيل", "تحصيل من مكتب المنصورة")).Succeeded);
        Assert.True((await treasury.AddManualEntryAsync(accountant, LedgerDirection.Out, 200m, "وقود", "تعبئة حافلة 101")).Succeeded);

        var summary = await treasury.SummaryAsync();
        Assert.Equal(500m, summary.TotalIn);
        Assert.Equal(200m, summary.TotalOut);
        Assert.Equal(300m, summary.Balance);

        var forbidden = await treasury.AddManualEntryAsync(clerk, LedgerDirection.In, 100m, "تحصيل", "محاولة غير مصرح بها");
        Assert.False(forbidden.Succeeded);
        Assert.Equal("forbidden", forbidden.Code);
        Assert.Equal(300m, (await treasury.SummaryAsync()).Balance);

        var zero = await treasury.AddManualEntryAsync(accountant, LedgerDirection.In, 0m, "تحصيل", "مبلغ صفر");
        Assert.False(zero.Succeeded);
        Assert.Equal("invalid_amount", zero.Code);
    }

    [Fact(DisplayName = "كل حجز وإلغاء يكتب سطرًا في سجل التدقيق باسم المستخدم ودوره")]
    public async Task Audit_WrittenForEveryOperation()
    {
        await using var fixture = new TestDb();
        await using var db = await fixture.CreateAsync();
        var ids = await Fixtures.SeedAsync(db, fixture, capacity: 5, price: 100m);
        var audit = new AuditService(db, fixture.Clock);
        var booking = new BookingService(db, fixture.Clock, audit);
        var clerk = new Actor(ids.ClerkId, "clerk", Role.BookingClerk, "جهاز الاستقبال", ids.OfficeId);

        var ticket = await booking.BookSeatAsync(new BookSeatRequest { TripId = ids.TripId, SeatNumber = 1, PassengerName = "راكب أول" }, clerk);
        await booking.CancelTicketAsync(ticket.Value!.Id, "طلب الراكب", clerk);

        var entries = await db.AuditLogs.OrderBy(a => a.Id).ToListAsync();
        Assert.Contains(entries, e => e.Action == "حجز تذكرة");
        Assert.Contains(entries, e => e.Action == "إلغاء تذكرة");

        var bookingEntry = entries.First(e => e.Action == "حجز تذكرة");
        Assert.Equal("clerk", bookingEntry.UserName);
        Assert.Equal("موظف حجز", bookingEntry.RoleName);
        Assert.Equal("جهاز الاستقبال", bookingEntry.Machine);
        Assert.Contains(ticket.Value.TicketNumber, bookingEntry.Details);
    }
}
