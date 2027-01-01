using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حدّ الخصم (الفكرة ٧): خصم تحت السقف يمر، وفوقه يتوقف ويطلب موافقة، والموافقة تُسجَّل في سجل التغيير
/// وتُستهلك مرة واحدة. الاختبار على قاعدة معزولة في /tmp — لا يمسّ بيانات المالك.
/// </summary>
public class DiscountCapAuditTests
{
    private static CodeBusDbContext Db()
    {
        var opts = new DbContextOptionsBuilder<CodeBusDbContext>()
            .UseSqlite("Data Source=/tmp/codebus-cap-" + Guid.NewGuid().ToString("N") + ".db").Options;
        var db = new CodeBusDbContext(opts);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class Clock : IAppClock { public DateTime UtcNow { get; set; } = new(2026, 12, 26, 6, 0, 0, DateTimeKind.Utc); }

    [Fact(DisplayName = "تحت السقف يمر · فوقه يتوقف ويطلب موافقة · الموافقة تُسجَّل وتُستهلك مرة واحدة")]
    public async Task Under_cap_passes_over_cap_needs_approval_and_is_audited()
    {
        using var db = Db();
        var clock = new Clock();
        var audit = new AuditService(db, clock);
        var settings = new SettingsService(db);
        var bookings = new BookingService(db, clock, audit);

        var office = new Office { Code = "OF", Name = "مكتب", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var clerkUser = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = office.Id };
        var mgrUser = new AppUser { UserName = "mgr", FullName = "مدير", PasswordHash = "x", Role = Role.Manager, IsActive = true, CreatedAtUtc = clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(clerkUser, mgrUser); await db.SaveChangesAsync();
        var clerk = new Actor(clerkUser.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);
        var manager = new Actor(mgrUser.Id, "mgr", Role.Manager, "اختبار", office.Id);

        var trip = new Trip
        {
            Code = "T-CAP", LineName = "طهطا - سوهاج", DepartureAtUtc = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc),
            OfficeId = office.Id, SeatCapacity = 40, TicketPrice = 1000m, Status = TripStatus.Scheduled, CreatedAtUtc = clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();

        // السقف ١٠٪ = ١٠٠ ج.م على تذكرة ١٠٠٠.
        await settings.SetAsync(SettingsService.SalesMaxDiscountPercent, "10");

        // ١) تحت السقف: ٨٠ ج.م ⇒ يمر بلا موافقة.
        var under = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب أ", PaidAmount = 920m, Discount = 80m, DiscountReason = "عرض"
        }, clerk);
        Assert.True(under.Succeeded, under.Error);
        Assert.Null(under.Value!.DiscountApprovalId);

        // ٢) فوق السقف بلا موافقة: ٣٠٠ ج.م ⇒ يتوقف ويطلب موافقة، ولا تُصدر تذكرة.
        var over = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب ب", PaidAmount = 700m, Discount = 300m, DiscountReason = "عرض"
        }, clerk);
        Assert.False(over.Succeeded);
        Assert.Equal("discount_over_limit", over.Code);
        Assert.DoesNotContain(await db.Tickets.AsNoTracking().ToListAsync(), t => t.SeatNumber == 2);

        // ٣) طلب موافقة ثم اعتماد المدير ⇒ سطران في سجل التغيير.
        var approvals = new DiscountApprovalService(db, audit, clock);
        var req = await approvals.RequestAsync(clerk, trip.Id, 2, "راكب ب", "0100", 1000m, 300m, "ظرف");
        Assert.True(req.Ok, req.Message);
        var decided = await approvals.DecideAsync(manager, req.Id, true, "موافق");
        Assert.True(decided.Ok, decided.Message);

        var log = await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "DiscountApproval").Select(a => a.Action).ToListAsync();
        Assert.Contains("طلب موافقة على خصم", log);
        Assert.Contains("موافقة على خصم", log);

        // ٤) إعادة الإصدار بالموافقة ⇒ تنجح، والتذكرة تحمل رقم الموافقة.
        var approved = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 2, PassengerName = "راكب ب", PaidAmount = 700m, Discount = 300m,
            DiscountReason = "عرض", ApprovalId = req.Id
        }, clerk);
        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal(req.Id, approved.Value!.DiscountApprovalId);

        // ٥) الموافقة استُهلكت: لا تُستخدم مرة ثانية لمقعد آخر.
        var reuse = await bookings.BookSeatAsync(new BookSeatRequest
        {
            TripId = trip.Id, SeatNumber = 3, PassengerName = "راكب ج", PaidAmount = 700m, Discount = 300m,
            DiscountReason = "عرض", ApprovalId = req.Id
        }, clerk);
        Assert.False(reuse.Succeeded);
    }
}
