using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// أمر main ٢٧ ديسمبر: التقارير المالية تقرأ من اليومية (مصدر واحد للبيانات).
/// هذا القفل يثبت أن إجماليات التقرير الشهري تساوي مجموع سطور اليومية لنفس الشهر — محسوبًا هنا يدويًا.
/// </summary>
public class MonthlyJournalMatchTests
{
    [Fact(DisplayName = "إجماليات الشهر من اليومية = مجموع سطورها (إيراد 4010/4020 ومصروف 5xxx)")]
    public async Task Journal_totals_match_manual_sum()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var clock = fx.Clock;
        var svc = new AccountingService(db, clock, new AuditService(db, clock), new SettingsService(db));

        db.JournalEntries.AddRange(
            new JournalEntry
            {
                EntryDate = "2026-12-10", CreatedAtUtc = clock.UtcNow, Memo = "بيع تذاكر", SourceType = "manual",
                CreatedBy = "t", Reference = "JE-A",
                Lines = new List<JournalLine>
                {
                    new() { AccountCode = "1010-01", Debit = 500m },
                    new() { AccountCode = "4010", Credit = 500m }
                }
            },
            new JournalEntry
            {
                EntryDate = "2026-12-12", CreatedAtUtc = clock.UtcNow, Memo = "شحن", SourceType = "manual",
                CreatedBy = "t", Reference = "JE-B",
                Lines = new List<JournalLine>
                {
                    new() { AccountCode = "1010-01", Debit = 120m },
                    new() { AccountCode = "4020", Credit = 120m }
                }
            },
            new JournalEntry
            {
                EntryDate = "2026-12-15", CreatedAtUtc = clock.UtcNow, Memo = "وقود", SourceType = "manual",
                CreatedBy = "t", Reference = "JE-C",
                Lines = new List<JournalLine>
                {
                    new() { AccountCode = "5010", Debit = 200m },
                    new() { AccountCode = "1010-01", Credit = 200m }
                }
            },
            new JournalEntry
            {
                EntryDate = "2026-11-30", CreatedAtUtc = clock.UtcNow, Memo = "شهر سابق", SourceType = "manual",
                CreatedBy = "t", Reference = "JE-OLD",
                Lines = new List<JournalLine>
                {
                    new() { AccountCode = "1010-01", Debit = 999m },
                    new() { AccountCode = "4010", Credit = 999m }
                }
            });
        await db.SaveChangesAsync();

        var (revenue, expense, entries) = await svc.JournalTotalsAsync("2026-12-01", "2026-12-31");

        Assert.Equal(620m, revenue);    // 500 + 120 — ولا يدخل قيد نوفمبر
        Assert.Equal(200m, expense);
        Assert.Equal(3, entries);

        // مطابقة مستقلة: مجموع سطور ديسمبر نفسه
        var decIds = await db.JournalEntries.Where(e => e.EntryDate.StartsWith("2026-12"))
            .Select(e => e.Id).ToListAsync();
        var lines = await db.JournalLines.Where(l => decIds.Contains(l.JournalEntryId)).ToListAsync();
        Assert.Equal(lines.Where(l => l.AccountCode is "4010" or "4020").Sum(l => l.Credit - l.Debit), revenue);
        Assert.Equal(lines.Where(l => l.AccountCode.StartsWith("5")).Sum(l => l.Debit - l.Credit), expense);
    }
}
