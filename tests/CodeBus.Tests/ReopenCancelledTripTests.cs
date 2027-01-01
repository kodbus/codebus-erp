using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// عيب المالك ٢٦ ديسمبر: «عند إلغاء رحلة وأريد أن أفعلها لا تفعل».
/// إلغاء الرحلة يبقيها في السجل، والإرجاع يعيدها مفتوحة بكل تذاكرها.
/// </summary>
public class ReopenCancelledTripTests
{
    [Fact(DisplayName = "إرجاع رحلة ملغاة: تعود مفتوحة وتذاكرها باقية بلا فقدان")]
    public async Task Cancelled_Trip_Can_Be_Reopened_With_Tickets_Intact()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "RO", Name = "مكتب الإرجاع", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        var owner = new AppUser { UserName = "ownerRO", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRO", Role.Owner, "اختبار", office.Id);

        var trip = new Trip
        {
            OfficeId = office.Id,
            Code = "R-TEST-1",
            LineName = "اختبار ← إرجاع",
            OriginCity = "طهطا",
            DestinationCity = "المرج",
            BusNumber = "TEST-1",
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(3),
            Status = TripStatus.Scheduled,
            SeatCapacity = 40,
            CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        var t1 = NewTicket(trip, 1, "راكب أول", "01000000011", office.Id, fx.Clock.UtcNow);
        var t2 = NewTicket(trip, 2, "راكب ثان", "01000000022", office.Id, fx.Clock.UtcNow);
        db.Tickets.AddRange(t1, t2);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);

        // ١) الإلغاء: الحالة ملغاة، والتذاكر لا تُمسّ
        var cancelled = await trips.ChangeStatusAsync(actor, trip.Id, TripStatus.Cancelled);
        Assert.True(cancelled.Succeeded, cancelled.Error);
        db.ChangeTracker.Clear();
        Assert.Equal(TripStatus.Cancelled, (await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id)).Status);
        Assert.Equal(2, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id));
        Assert.Equal(0, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id && t.Status != TicketStatus.Issued));

        // ٢) الإرجاع: تعود مفتوحة (كانت ترفض قبل الإصلاح برسالة «الرحلة ليست مغلقة»)
        var reopened = await trips.ReopenTripAsync(actor, trip.Id, "اختبار الإرجاع");
        Assert.True(reopened.Succeeded, reopened.Error);
        db.ChangeTracker.Clear();
        Assert.Equal(TripStatus.Scheduled, (await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id)).Status);

        // ٣) التذاكر باقية كما هي، والمقاعد ما زالت محجوزة
        Assert.Equal(2, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued));
        Assert.Equal(new[] { 1, 2 }, await db.Tickets.AsNoTracking().Where(t => t.TripId == trip.Id).OrderBy(t => t.SeatNumber).Select(t => t.SeatNumber).ToArrayAsync());
    }

    private static Ticket NewTicket(Trip trip, int seat, string name, string phone, int officeId, DateTime now) => new()
    {
        TicketNumber = $"T-RO-{seat}-{Guid.NewGuid():N}".Substring(0, 20),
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
