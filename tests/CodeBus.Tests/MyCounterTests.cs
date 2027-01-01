using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// طلب المالك ٢٧ ديسمبر: «عدّاد الموظف الشخصي» — كل موظف يرى أرقامه هو فقط لليوم:
/// تذاكره وقيمتها، وحركاته النقدية وصافيها. لا أرقام زملائه.
/// </summary>
public class MyCounterTests
{
    private static Ticket T(int id, int user, decimal paid, DateTime at, int tripId, TicketStatus status = TicketStatus.Issued) => new()
    {
        Id = id, IssuedByUserId = user, PaidAmount = paid, IssuedAtUtc = at, Status = status,
        TripId = tripId, SeatNumber = id, PassengerName = "راكب", PassengerPhone = "01000000000", TicketNumber = "T-" + id
    };

    private static TreasuryTransaction X(int id, int user, LedgerDirection dir, decimal amount, DateTime at) => new()
    {
        Id = id, UserId = user, Direction = dir, Amount = amount, OccurredAtUtc = at, Category = "بيع", Description = "اختبار"
    };

    [Fact(DisplayName = "عدّادي اليوم: يحسب تذاكري وحركاتي أنا فقط، ويلغي الملغاة، ويتجاهل الأمس")]
    public async Task Counter_counts_only_my_today()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "MC", Name = "مكتب العدّاد", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var me = new AppUser { UserName = "me", FullName = "أنا", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        var other = new AppUser { UserName = "other", FullName = "زميل", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.AddRange(me, other);
        await db.SaveChangesAsync();
        var actor = new Actor(me.Id, "me", Role.BookingClerk, "اختبار", office.Id);

        var trip = new Trip
        {
            Code = "TR-MC", LineName = "خط العدّاد", OriginCity = "طهطا", DestinationCity = "رمسيس",
            DepartureAtUtc = fx.Clock.UtcNow, BusNumber = "100", SeatCapacity = 40, TicketPrice = 75m, OfficeId = office.Id
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        var today = fx.Clock.UtcNow.AddHours(-1);        // قبل ساعة
        var yesterday = fx.Clock.UtcNow.AddDays(-1);
        db.Tickets.AddRange(
            T(1, me.Id, 75m, today, trip.Id),
            T(2, me.Id, 100m, today, trip.Id),
            T(3, me.Id, 500m, today, trip.Id, TicketStatus.Cancelled),   // ملغاة: لا تُحتسب
            T(4, me.Id, 400m, yesterday, trip.Id),                        // أمس: خارج اليوم
            T(5, other.Id, 300m, today, trip.Id));                        // زميل: لا يظهر عندي
        db.TreasuryTransactions.AddRange(
            X(1, me.Id, LedgerDirection.In, 175m, today),
            X(2, me.Id, LedgerDirection.Out, 25m, today),
            X(3, other.Id, LedgerDirection.In, 900m, today),
            X(4, me.Id, LedgerDirection.In, 500m, yesterday));
        await db.SaveChangesAsync();

        var c = await new MyCounterService(db, fx.Clock).TodayAsync(actor);
        Assert.Equal(2, c.Tickets);
        Assert.Equal(175m, c.TicketsValue);
        Assert.Equal(2, c.CashEntries);
        Assert.Equal(175m, c.CashIn);
        Assert.Equal(25m, c.CashOut);
        Assert.Equal(150m, c.CashNet);
        Assert.False(c.IsEmpty);
    }

    [Fact(DisplayName = "عدّادي اليوم: موظف بلا حركة يرى «فارغ» فلا تُعرض له بطاقة أصفار")]
    public async Task Counter_is_empty_without_activity()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var actor = new Actor(77, "nobody", Role.BookingClerk, "اختبار", 1);
        var c = await new MyCounterService(db, fx.Clock).TodayAsync(actor);
        Assert.True(c.IsEmpty);
        Assert.Equal(0, c.Tickets);
        Assert.Equal(0m, c.CashNet);
    }
    [Fact(DisplayName = "عدّادي اليوم: حدود اليوم تتبع توقيت القاهرة الصيفي (+٣) لا طرحًا ثابتًا")]
    public async Task Counter_uses_cairo_dst_offset()
    {
        // ١٥ يوليو ٢٠٢٦: مصر على التوقيت الصيفي (UTC+3). الساعة ٢١:٣٠ UTC = ٠٠:٣٠ فجر ١٦ يوليو بالقاهرة.
        await using var fx = new TestDb(new DateTime(2026, 7, 15, 21, 30, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "D1", Name = "مكتب الصيف", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var me = new AppUser { UserName = "summer", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(me);
        await db.SaveChangesAsync();
        var trip = new Trip { Code = "TR-D1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", DepartureAtUtc = fx.Clock.UtcNow, BusNumber = "1", SeatCapacity = 40, TicketPrice = 50m, OfficeId = office.Id };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        var actor = new Actor(me.Id, "summer", Role.BookingClerk, "اختبار", office.Id);

        // ٢١:١٠ UTC = ٠٠:١٠ بالقاهرة ١٦ يوليو ⇒ داخل «اليوم» الجديد.
        db.Tickets.Add(T(1, me.Id, 50m, new DateTime(2026, 7, 15, 21, 10, 0, DateTimeKind.Utc), trip.Id));
        // ٢٠:٥٠ UTC = ٢٣:٥٠ بالقاهرة ١٥ يوليو ⇒ أمس.
        db.Tickets.Add(T(2, me.Id, 70m, new DateTime(2026, 7, 15, 20, 50, 0, DateTimeKind.Utc), trip.Id));
        await db.SaveChangesAsync();

        var c = await new MyCounterService(db, fx.Clock).TodayAsync(actor);
        Assert.Equal(1, c.Tickets);
        Assert.Equal(50m, c.TicketsValue);
    }
}