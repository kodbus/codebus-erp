using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// البند ٢٢ (طلب المالك ٢٦ ديسمبر): المقعد الذي يتحرَّر بإلغاء تذكرة يُعرض تلقائيًا
/// على أول واحد في قائمة الانتظار، بالترتيب الزمني، بلا تدخل يدوي.
/// </summary>
public class WaitlistAutoOfferTests
{
    [Fact(DisplayName = "قائمة الانتظار: إلغاء تذكرة يعرض المقعد على أول المنتظرين تلقائيًا")]
    public async Task Cancel_Offers_Freed_Seat_To_First_Waiting()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "WL", Name = "مكتب الانتظار", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        var owner = new AppUser { UserName = "ownerWL", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerWL", Role.Owner, "اختبار", office.Id);

        // رحلة بسعة مقعدين، بعد ساعة من الآن
        var trip = new Trip
        {
            OfficeId = office.Id,
            LineName = "اختبار ← انتظار",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(1),
            Status = TripStatus.Scheduled,
            SeatCapacity = 2,
            CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        // مقعدان مشغولان بتذكرتين
        var t1 = NewTicket(trip, 1, "راكب أول", "01000000011", office.Id, fx.Clock.UtcNow);
        var t2 = NewTicket(trip, 2, "راكب ثان", "01000000022", office.Id, fx.Clock.UtcNow);
        db.Tickets.AddRange(t1, t2);
        await db.SaveChangesAsync();
        db.SeatAllocations.AddRange(
            new SeatAllocation { TripId = trip.Id, SeatNumber = 1, TicketId = t1.Id, CreatedAtUtc = fx.Clock.UtcNow },
            new SeatAllocation { TripId = trip.Id, SeatNumber = 2, TicketId = t2.Id, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var waitlist = new SeatWaitlistService(db, audit, fx.Clock);
        var first = await waitlist.AddAsync(actor, trip.Id, "أول منتظر", "01000000033", 1, null);
        var second = await waitlist.AddAsync(actor, trip.Id, "ثاني منتظر", "01000000044", 1, null);
        Assert.True(first.Succeeded, first.Error);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(2, await waitlist.WaitingCountAsync(trip.Id));

        // إلغاء التذكرة الأولى: المقعد ١ يتحرَّر
        var booking = new BookingService(db, fx.Clock, audit);
        var cancelled = await booking.CancelTicketAsync(t1.Id, "اختبار قائمة الانتظار", actor);
        Assert.True(cancelled.Succeeded, cancelled.Error);

        var rows = await db.SeatWaitlists.AsNoTracking().Where(w => w.TripId == trip.Id).OrderBy(w => w.Id).ToListAsync();
        Assert.Equal(SeatWaitlistService.Offered, rows[0].Status);
        Assert.Equal(1, rows[0].OfferedSeat);
        Assert.Equal(SeatWaitlistService.Waiting, rows[1].Status);
        Assert.Null(rows[1].OfferedSeat);
        // العدّاد العام يحسب المنتظر والمعروض عليه معًا (٢)، والمنتظر بلا عرض واحد فقط.
        Assert.Equal(2, await waitlist.WaitingCountAsync(trip.Id));
        Assert.Equal(1, await db.SeatWaitlists.AsNoTracking().CountAsync(w => w.TripId == trip.Id && w.Status == SeatWaitlistService.Waiting));
    }

    private static Ticket NewTicket(Trip trip, int seat, string name, string phone, int officeId, DateTime now) => new()
    {
        TicketNumber = $"T-TEST-{seat}-{Guid.NewGuid():N}".Substring(0, 20),
        TripId = trip.Id,
        OfficeId = officeId,
        SeatNumber = seat,
        PassengerName = name,
        PassengerPhone = phone,
        Price = 100m,
        PaidAmount = 100m,
        Status = TicketStatus.Issued,
        IssuedAtUtc = now,
        IssuedByUserId = 1,
        BoardStationId = null,
        AlightStationId = null
    };
}
