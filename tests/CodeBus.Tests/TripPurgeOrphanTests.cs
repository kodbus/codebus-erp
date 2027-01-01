using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// عيب ١ يناير (٤ قيود يتيمة 920–923): «حذف رحلة فحص» كان يحذف الحركات العكسية أولًا
/// ثم يبحث عن القيود في الحركات الباقية، فتبقى قيود العكس بلا حركة.
/// الحارس: بعد الحذف لا يبقى قيد خزينة بلا حركة، ولا حركة سارية بلا قيد.
/// </summary>
public class TripPurgeOrphanTests
{
    [Fact(DisplayName = "حذف رحلة فحص عليها عكوس: لا يبقى قيد بلا حركة ولا حركة بلا قيد")]
    public async Task Purge_Leaves_No_Orphans()
    {
        var fx = new TestDb(new DateTime(2027, 1, 1, 6, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "PO", Name = "مكتب الحذف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPO", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPO", Role.Owner, "اختبار", office.Id);

        var trip = new Trip
        {
            OfficeId = office.Id, Code = "PO-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "7", DepartureAtUtc = fx.Clock.UtcNow.AddHours(2), Status = TripStatus.Cancelled,
            SeatCapacity = 10, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        // أربع حركات أصلية + أربع عكسية، ولكل واحدة قيدها — نفس شكل ما تركه الإلغاء على الحيّة.
        for (var i = 1; i <= 4; i++)
        {
            var original = new TreasuryTransaction
            {
                OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 120m,
                Category = "بيع تذاكر", Description = $"بيع {i}", TripId = trip.Id, UserId = owner.Id,
                ReferenceNumber = $"PO-S-{i}", OfficeId = office.Id, ReversedAtUtc = fx.Clock.UtcNow, ReversalReason = "إلغاء رحلة"
            };
            db.TreasuryTransactions.Add(original);
            await db.SaveChangesAsync();
            AddEntry(db, fx, office, original, "PO-JV-" + i);

            var rev = new TreasuryTransaction
            {
                OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.Out, Amount = 120m,
                Category = "قيد عكسي", Description = $"عكس {i}", TripId = trip.Id, UserId = owner.Id,
                ReferenceNumber = $"PO-REV-{i}", OfficeId = office.Id, ReversalOfTransactionId = original.Id
            };
            db.TreasuryTransactions.Add(rev);
            await db.SaveChangesAsync();
            AddEntry(db, fx, office, rev, "PO-JV-R" + i);
        }

        var before = await CountOrphansAsync(db);
        Assert.Equal(0, before);

        var audit = new AuditService(db, fx.Clock);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = $"Data Source={fx.Path}"
            }).Build();
        var backup = new BackupService(db, audit, config);
        var purge = new TripPurgeService(db, backup, audit);

        var result = await purge.PurgeAsync(actor, trip.Id, "اختبار العيب");
        Assert.True(result.Succeeded, result.Error);

        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.Trips.AsNoTracking().CountAsync(t => t.Id == trip.Id));
        Assert.Equal(0, await db.TreasuryTransactions.AsNoTracking().CountAsync(t => t.TripId == trip.Id));
        Assert.Equal(0, await CountOrphansAsync(db));

        // ولا حركة سارية بلا قيد في القاعدة كلها
        var unposted = await UnpostedCountAsync(db);
        Assert.Equal(0, unposted);

        var log = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "حذف رحلة فحص").OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        Assert.NotNull(log);
        Assert.Contains("PO-1", log!.Details);
    }

    private static void AddEntry(CodeBusDbContext db, TestDb fx, Office office, TreasuryTransaction move, string reference)
    {
        var entry = new JournalEntry
        {
            EntryDate = "2027-01-01", CreatedAtUtc = fx.Clock.UtcNow, Memo = move.Description,
            SourceType = TreasuryPostingService.SourceType, SourceId = move.Id.ToString(),
            OfficeId = office.Id, CreatedBy = "ownerPO", Reference = reference, CompanyId = 1
        };
        entry.Lines.Add(new JournalLine { AccountCode = "1010", Debit = move.Direction == LedgerDirection.In ? 120m : 0m, Credit = move.Direction == LedgerDirection.In ? 0m : 120m, Memo = "نقدية" });
        entry.Lines.Add(new JournalLine { AccountCode = "4010", Debit = move.Direction == LedgerDirection.In ? 0m : 120m, Credit = move.Direction == LedgerDirection.In ? 120m : 0m, Memo = "إيراد" });
        db.JournalEntries.Add(entry);
        db.SaveChanges();
    }

    private static async Task<int> CountOrphansAsync(CodeBusDbContext db)
    {
        var txIds = (await db.TreasuryTransactions.AsNoTracking().Select(t => t.Id).ToListAsync()).ToHashSet();
        var entries = await db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null)
            .Select(e => e.SourceId!).ToListAsync();
        return entries.Count(s => !int.TryParse(s, out var id) || !txIds.Contains(id));
    }

    private static async Task<int> UnpostedCountAsync(CodeBusDbContext db)
    {
        var posted = (await db.JournalEntries.AsNoTracking()
                .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null)
                .Select(e => e.SourceId!).ToListAsync())
            .Where(s => int.TryParse(s, out _)).Select(int.Parse).ToHashSet();
        var moves = await db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.ReversedAtUtc == null).Select(t => t.Id).ToListAsync();
        return moves.Count(m => !posted.Contains(m));
    }
}
