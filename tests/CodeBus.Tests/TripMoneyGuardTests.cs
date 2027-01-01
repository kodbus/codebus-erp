using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// حماية الإيراد (أمر main ٢٨ ديسمبر): رحلة عليها حركة مالية أو قيد لا تُمحى بحذف،
/// وتُلغى بقيد عكسي يُحفظ الأصل ويظهر في اليومية. الحذف مسموح فقط لرحلة بلا حركة ولا قيد.
/// </summary>
public class TripMoneyGuardTests
{
    [Fact(DisplayName = "حماية: رحلة عليها حركة مالية لا تُحذف ويُقال السبب بالأرقام")]
    public async Task Trip_With_Money_Is_Not_Deleted()
    {
        var (fx, db, actor, trip) = await SeedAsync();
        await using var _db = db;
        db.TreasuryTransactions.Add(new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 350m,
            Category = "تذاكر", Description = "بيع تذاكر الرحلة", TripId = trip.Id,
            UserId = actor.UserId, ReferenceNumber = "TR-TEST1", OfficeId = trip.OfficeId
        });
        trip.Status = TripStatus.Cancelled;
        await db.SaveChangesAsync();

        var svc = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var res = await svc.PurgeCancelledAsync(actor, default, new[] { trip.Id });
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal(0, res.Value.Deleted);
        Assert.NotNull(await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trip.Id));

        var blockers = await svc.PurgeBlockersAsync(actor);
        Assert.True(blockers.ContainsKey(trip.Id));
        Assert.Contains("حركة مالية", blockers[trip.Id]);
        Assert.Contains("350", blockers[trip.Id]);
        Assert.Contains("قيد عكسي", blockers[trip.Id]);
    }

    [Fact(DisplayName = "حماية: رحلة بلا حركة ولا قيد تُحذف عاديًا")]
    public async Task Trip_Without_Money_Is_Deleted()
    {
        var (fx, db, actor, trip) = await SeedAsync();
        await using var _db = db;
        trip.Status = TripStatus.Cancelled;
        await db.SaveChangesAsync();
        var svc = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var res = await svc.PurgeCancelledAsync(actor, default, new[] { trip.Id });
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal(1, res.Value.Deleted);
        Assert.Null(await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trip.Id));
    }

    [Fact(DisplayName = "حماية: إلغاء رحلة عليها مال يترك الأصل ويضيف قيدًا عكسيًا متوازنًا")]
    public async Task Cancel_Posts_Reversal_And_Keeps_Original()
    {
        var (fx, db, actor, trip) = await SeedAsync();
        await using var _db = db;
        var move = new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 200m,
            Category = "تذاكر", Description = "بيع تذاكر", TripId = trip.Id,
            UserId = actor.UserId, ReferenceNumber = "TR-TEST2", OfficeId = trip.OfficeId
        };
        db.TreasuryTransactions.Add(move);
        await db.SaveChangesAsync();

        var svc = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var r = await svc.ChangeStatusAsync(actor, trip.Id, TripStatus.Cancelled);
        Assert.True(r.Succeeded, r.Error);

        // الأصل باقٍ وملغى، والحركة العكسية موجودة بنفس المبلغ
        var all = await db.TreasuryTransactions.AsNoTracking().Where(t => t.TripId == trip.Id).ToListAsync();
        Assert.Equal(2, all.Count);
        var original = all.First(t => t.Id == move.Id);
        Assert.NotNull(original.ReversedAtUtc);
        var rev = all.First(t => t.ReversalOfTransactionId == move.Id);
        Assert.Equal(200m, rev.Amount);
        Assert.Equal(LedgerDirection.Out, rev.Direction);

        // قيد عكسي متوازن في اليومية
        var entry = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstOrDefaultAsync(e => e.SourceId == rev.Id.ToString());
        Assert.NotNull(entry);
        Assert.Equal(entry!.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
        Assert.Equal(200m, entry.Lines.Sum(l => l.Debit));

        // الرحلة نفسها ما زالت موجودة (لم تُمحَ)
        Assert.NotNull(await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trip.Id));
    }

    private static async Task<(TestDb fx, CodeBus.Core.Data.CodeBusDbContext db, Actor actor, Trip trip)> SeedAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 7, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "TM1", Name = "مكتب الحماية", IsActive = true };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var user = new AppUser { UserName = "ownerTM", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var actor = new Actor(user.Id, "ownerTM", Role.Owner, "اختبار", office.Id);
        var trip = new Trip
        {
            Code = "T-GUARD-1", LineName = "خط الحماية", OfficeId = office.Id,
            DepartureAtUtc = fx.Clock.UtcNow.AddHours(3), Status = TripStatus.Scheduled,
            SeatCapacity = 50, BusNumber = "900"
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return (fx, db, actor, trip);
    }
}
