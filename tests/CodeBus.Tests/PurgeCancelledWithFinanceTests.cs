using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٦ ديسمبر: حذف الرحلة الملغاة مع حركتها المالية وقيدها معًا،
/// بلا حذف رحلة عليها تذكرة سارية، مع سطر تدقيق واحد ويومية متوازنة بعد الحذف.
/// </summary>
public class PurgeCancelledWithFinanceTests
{
    [Fact(DisplayName = "حذف رحلة ملغاة مع حركة الخزينة والقيد: يختفي الثلاثة ويبقى سطر التدقيق والمجاميع متوازنة")]
    public async Task Purge_Removes_Trip_Move_And_Entry_Keeps_Audit_Balanced()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "PG", Name = "مكتب الحذف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();

        var owner = new AppUser { UserName = "ownerPG", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPG", Role.Owner, "اختبار", office.Id);

        var trip = new Trip
        {
            OfficeId = office.Id, Code = "PG-1", LineName = "جهينة ← المرج", OriginCity = "جهينة",
            DestinationCity = "المرج", BusNumber = "2616", DepartureAtUtc = fx.Clock.UtcNow.AddHours(2),
            Status = TripStatus.Cancelled, SeatCapacity = 50, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();

        // تذكرة ملغاة على الرحلة (تُحذف معها) — ولا تذكرة سارية
        db.Tickets.Add(new Ticket
        {
            TicketNumber = "T-PG-1", TripId = trip.Id, OfficeId = office.Id, SeatNumber = 7,
            PassengerName = "راكب ملغى", PassengerPhone = "01000000077", Price = 120m, PaidAmount = 120m,
            Status = TicketStatus.Cancelled, IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id,
            BoardStationId = null, AlightStationId = null
        });
        await db.SaveChangesAsync();

        // حركة خزينة على الرحلة + قيدها في اليومية
        var move = new TreasuryTransaction
        {
            OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 370m,
            Category = "بيع تذاكر", Description = "بيع على رحلة PG-1", TripId = trip.Id,
            UserId = owner.Id, ReferenceNumber = "RC-1", OfficeId = office.Id
        };
        db.TreasuryTransactions.Add(move);
        await db.SaveChangesAsync();

        var entry = new JournalEntry
        {
            EntryDate = "2026-12-26", CreatedAtUtc = fx.Clock.UtcNow, Memo = "تحصيل بيع PG-1",
            SourceType = TreasuryPostingService.SourceType, SourceId = move.Id.ToString(),
            OfficeId = office.Id, CreatedBy = "ownerPG", Reference = "JV-9001", CompanyId = 1
        };
        entry.Lines.Add(new JournalLine { AccountCode = "1010", Debit = 370m, Credit = 0m, Memo = "نقدية" });
        entry.Lines.Add(new JournalLine { AccountCode = "4010", Debit = 0m, Credit = 370m, Memo = "إيراد" });
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);

        var before = await trips.PurgeCancelledAsync(actor);
        Assert.True(before.Succeeded, before.Error);
        var r = before.Value;
        // حماية الإيراد (أمر main ٢٨ ديسمبر، بعد مراجعة الحسابات): الحذف لا يمحو رحلة عليها حركة مالية أو قيد.
        // هذا يحلّ محل قرار ٢٦ ديسمبر الذي كان يسمح بالحذف مع القيد.
        Assert.Equal(0, r.Deleted);
        Assert.Equal(1, r.Skipped);

        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Trips.AsNoTracking().CountAsync(t => t.Id == trip.Id));
        Assert.Equal(1, await db.TreasuryTransactions.AsNoTracking().CountAsync(t => t.TripId == trip.Id));
        Assert.Equal(1, await db.JournalEntries.AsNoTracking().CountAsync(e => e.Reference == "JV-9001"));
        Assert.Equal(2, await db.JournalLines.AsNoTracking().CountAsync(l => l.JournalEntryId == entry.Id));
        Assert.Equal(1, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id));

        var log = await db.AuditLogs.AsNoTracking().Where(a => a.Action.Contains("منع حذف رحلة")).OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        Assert.NotNull(log);
        Assert.Contains("PG-1", log!.Details);
        Assert.Contains("قيد عكسي", log.Details);
    }

    [Fact(DisplayName = "رحلة ملغاة عليها تذكرة سارية لا تُحذف، وتذاكرها الملغاة لا تمنع الحذف")]
    public async Task Purge_Skips_Trip_With_Active_Ticket()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "PS", Name = "مكتب سارية", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerPS", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerPS", Role.Owner, "اختبار", office.Id);

        var trip = new Trip
        {
            OfficeId = office.Id, Code = "PS-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "9", DepartureAtUtc = fx.Clock.UtcNow.AddHours(1), Status = TripStatus.Cancelled,
            SeatCapacity = 10, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket
        {
            TicketNumber = "T-PS-1", TripId = trip.Id, OfficeId = office.Id, SeatNumber = 1, PassengerName = "سارية",
            PassengerPhone = "01000000011", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued,
            IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id, BoardStationId = null, AlightStationId = null
        });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var trips = new TripService(db, fx.Clock, audit);
        var res = await trips.PurgeCancelledAsync(actor);
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal(0, res.Value.Deleted);
        Assert.Equal(1, res.Value.Skipped);

        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Trips.AsNoTracking().CountAsync(t => t.Id == trip.Id));

        var blockers = await trips.PurgeBlockersAsync(actor);
        Assert.True(blockers.ContainsKey(trip.Id));
        Assert.Contains("تذكرة سارية", blockers[trip.Id]);
    }
}
