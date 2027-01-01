using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// كشف حساب من اليومية (أمر main ٢٧ ديسمبر): يسرد كل سطور حساب واحد مع مرجع القيد وبيانه،
/// ويجمع المدين والدائن — به تُشخَّص الأرصدة السالبة بدقة بدل الاعتماد على آخر ١٥٠ قيدًا.
/// </summary>
public class AccountLedgerTests
{
    [Fact(DisplayName = "كشف الحساب: يجمع مدين/دائن الحساب فقط، ويرتّب بالتاريخ، ويتجاهل حسابًا آخر")]
    public async Task Account_ledger_lists_only_that_account()
    {
        await using var fx = new TestDb(new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc));
        await using var db = await fx.CreateAsync();
        var svc = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), new SettingsService(db));

        db.JournalEntries.AddRange(
            new JournalEntry
            {
                EntryDate = "2026-12-05", CreatedAtUtc = fx.Clock.UtcNow, Memo = "بيع آجل", SourceType = "manual",
                CreatedBy = "t", Reference = "JE-1",
                Lines = new List<JournalLine>
                {
                    new() { AccountCode = "1100", Debit = 680m },
                    new() { AccountCode = "4010", Credit = 680m }
                }
            },
            new JournalEntry
            {
                EntryDate = "2026-12-09", CreatedAtUtc = fx.Clock.UtcNow, Memo = "إسقاط متبقٍ", SourceType = "ticketwriteoff",
                CreatedBy = "t", Reference = "JE-WO-1",
                Lines = new List<JournalLine>
                {
                    new() { AccountCode = "5070", Debit = 100m },
                    new() { AccountCode = "1100", Credit = 100m }
                }
            });
        await db.SaveChangesAsync();

        var (lines, dr, cr) = await svc.AccountLedgerAsync("1100");
        Assert.Equal(2, lines.Count);
        Assert.Equal(680m, dr);
        Assert.Equal(100m, cr);
        Assert.Equal(580m, dr - cr);
        Assert.Equal("JE-1", lines[0].Reference);          // مرتّب بالتاريخ
        Assert.Equal("JE-WO-1", lines[1].Reference);
        Assert.DoesNotContain(lines, l => l.Reference == "JE-X");
    }
}
