using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// شدّ القاعدة (أمر main ٢٥ ديسمبر): المخالفة تُرفض **من قاعدة البيانات** لا من الكود —
/// تذكرة سارية مكررة على المقعد نفسه، مبلغ خزينة غير موجب، حركة بلا مكتب، وسطر قيد بطرفين أو بحساب غير موجود.
/// </summary>
public class DatabaseConstraintTests
{
    private static async Task<(TestDb Fx, CodeBusDbContext Db, SeedIds Seed)> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var seed = await Fixtures.SeedAsync(db, fx);
        db.Accounts.Add(new Account { Code = "1010", Name = "نقدية", Type = "asset", Nature = "dr", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();
        return (fx, db, seed);
    }

    [Fact(DisplayName = "تذكرة سارية مكررة على (الرحلة، المقعد) تُرفض من القاعدة، والملغاة لا تُمنع")]
    public async Task Duplicate_Active_Seat_Rejected_By_Database()
    {
        var (fx, db, seed) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var officeId = seed.OfficeId;
        db.Tickets.Add(new Ticket { TicketNumber = "DC-1", TripId = seed.TripId, SeatNumber = 3, PassengerName = "أ", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, OfficeId = officeId, IssuedAtUtc = fx.Clock.UtcNow });
        db.Tickets.Add(new Ticket { TicketNumber = "DC-2", TripId = seed.TripId, SeatNumber = 3, PassengerName = "ب", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Cancelled, OfficeId = officeId, IssuedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();   // الملغاة مع السارية: مسموح

        db.Tickets.Add(new Ticket { TicketNumber = "DC-3", TripId = seed.TripId, SeatNumber = 3, PassengerName = "ج", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued, OfficeId = officeId, IssuedAtUtc = fx.Clock.UtcNow });
        var ex = await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("UNIQUE", ex.InnerException?.Message ?? ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "حركة خزينة بمبلغ صفر أو سالب تُرفض من القاعدة")]
    public async Task NonPositive_Treasury_Amount_Rejected()
    {
        var (fx, db, seed) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;
        var officeId = seed.OfficeId;
        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 0m, Category = "اختبار", UserId = 1, OfficeId = officeId, ReferenceNumber = "DC-T1" });
        var ex = await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("treasury_amount_must_be_positive", ex.InnerException?.Message ?? ex.Message);
    }

    [Fact(DisplayName = "حركة خزينة بمكتب غير موجود تُرفض، وسطر قيد بطرفين أو بحساب غير موجود يُرفض")]
    public async Task Foreign_Key_And_Side_Rules_Rejected()
    {
        var (fx, db, seed) = await SetupAsync();
        await using var _fx = fx; await using var _db = db;

        db.TreasuryTransactions.Add(new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 50m, Category = "اختبار", UserId = 1, OfficeId = 999999, ReferenceNumber = "DC-T2" });
        var ex1 = await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("treasury_office_not_found", ex1.InnerException?.Message ?? ex1.Message);
        db.ChangeTracker.Clear();

        var entry = new JournalEntry { EntryDate = "2026-12-25", CreatedAtUtc = fx.Clock.UtcNow, Memo = "اختبار", SourceType = "manual", SourceId = "x", CreatedBy = "test", Reference = "JE-DC1" };
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();

        db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "1010", Debit = 10m, Credit = 10m, Memo = "طرفان" });
        var ex2 = await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("journal_line_one_positive_side_required", ex2.InnerException?.Message ?? ex2.Message);
        db.ChangeTracker.Clear();

        db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "9999", Debit = 10m, Credit = 0m, Memo = "حساب وهمي" });
        var ex3 = await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("journal_line_account_not_found", ex3.InnerException?.Message ?? ex3.Message);
        db.ChangeTracker.Clear();

        // الحساب الفرعي لمكتب (1010-37) مقبول لأن أصله 1010 في الدليل — كما على الحيّة.
        db.JournalLines.Add(new JournalLine { JournalEntryId = entry.Id, AccountCode = "1010-37", Debit = 10m, Credit = 0m, Memo = "خزينة مكتب" });
        await db.SaveChangesAsync();
    }
}
